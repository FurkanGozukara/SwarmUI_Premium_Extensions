/** SwarmUI classes Ideogram 4.6 checkpoints as Ideogram 4 ('ideogram-4'); the browser has no model header, so the file name
 * tells 4.6 apart (the server checks the header). */
function ideogram46ModelSelected() {
    return currentModelHelper?.curCompatClass == 'ideogram-4' && /ideogram[ _.-]?4[._]6/i.test(`${currentModelHelper?.curModel || ''}`);
}

let ideogram46FeatureSeen = false;
featureSetChangers.push(() => {
    let flag = 'secourses_ideogram46';
    ideogram46FeatureSeen ||= currentBackendFeatureSet.includes(flag);
    if (!ideogram46FeatureSeen) {
        return [[], []];
    }
    return ideogram46ModelSelected() ? [[flag], []] : [[], [flag]];
});

/** Reference tokens as SECoursesAudioTools ideogram46_nodes.py counts them (Ideogram's pipeline): each image at most 4096x4096
 * pixels with both sides floored to the 32 px token grid, one token per 32x32 pixels, 20,480 tokens for all images together. */
const Ideogram46Tokens = {
    side: 32,
    budget: 20480,
    maxPixels: 4096 * 4096,
    pyRound(x) {
        let r = Math.round(x);
        return Math.abs(x % 1) == 0.5 && r % 2 ? r - 1 : r;
    },
    snap(w, h) {
        let scale = Math.min(1, Math.sqrt(this.maxPixels / (w * h)));
        return [Math.max(this.side, Math.floor(Math.floor(w * scale) / this.side) * this.side), Math.max(this.side, Math.floor(Math.floor(h * scale) / this.side) * this.side)];
    },
    fit(w, h, area, multiple = 16) {
        let scale = Math.sqrt(area / (w * h));
        return [Math.max(multiple, this.pyRound(w * scale / multiple) * multiple), Math.max(multiple, this.pyRound(h * scale / multiple) * multiple)];
    },
    count(sizes) {
        return sizes.reduce((sum, [w, h]) => sum + Math.floor(w / this.side) * Math.floor(h / this.side), 0);
    },
    /** reference_sizes(): Original or Match (references larger than the result scaled to its area), then all scaled down together to fit the budget. */
    references(sizes, result) {
        let base = sizes.map(([w, h]) => this.snap(w, h));
        if (result) {
            let area = result[0] * result[1];
            base = base.map(([w, h]) => w * h > area ? this.snap(...this.fit(w, h, area)) : [w, h]);
        }
        let target = base, factor = 1;
        while (this.count(target) > this.budget) {
            factor *= Math.sqrt(this.budget / this.count(target)) * 0.999;
            target = base.map(([w, h]) => this.snap(Math.max(this.side, Math.floor(w * factor)), Math.max(this.side, Math.floor(h * factor))));
        }
        return target;
    },
    /** result_size(): text to image and Exact use Width x Height; Original image 1's snapped size; Auto image 1's shape at the Width x Height area. */
    result(mode, first, w, h) {
        if (!first || mode.startsWith('Exact')) {
            return [Math.floor(w / 16) * 16, Math.floor(h / 16) * 16];
        }
        if (mode.startsWith('Original')) {
            return this.snap(...first);
        }
        let size = this.fit(...first, w * h);
        if (size[0] * size[1] > this.maxPixels) {
            size = this.fit(...size, this.maxPixels - 1).map(v => Math.floor(v / 16) * 16);
        }
        return size;
    },
};

/** The token meter of the MiniMax H3 References extension (loaded after this script): register once its registry exists. */
postParamBuildSteps.push(() => {
    if (typeof PromptTokenEstimators == 'undefined' || PromptTokenEstimators.some(e => e.id == 'ideogram-4.6')) {
        return;
    }
    PromptTokenEstimators.push({
        id: 'ideogram-4.6',
        matches: (compat) => compat == 'ideogram-4' && ideogram46ModelSelected(),
        async estimate(ctx) {
            let T = Ideogram46Tokens, sizes = [], approximate = false;
            for (let container of ctx.promptImages) {
                let image = container.querySelector('img.alt-prompt-image');
                let probe = await ctx.probe(image, 'image', image?.dataset?.filedata || image?.src);
                if (probe?.width > 0 && probe?.height > 0) {
                    sizes.push([probe.width, probe.height]);
                }
                else {
                    approximate = true;
                }
            }
            let width = Number(ctx.param('width')) || 2048, height = Number(ctx.param('height')) || 2048;
            let advanced = ctx.param('ideogramadvanced') === true;
            let [w, h] = T.result(advanced ? ctx.param('ideogrameditsize') || 'Auto' : 'Exact', sizes[0], width, height);
            let match = advanced && `${ctx.param('ideogramreferencesize') || ''}`.startsWith('Match');
            let references = advanced ? T.references(sizes, match ? [w, h] : null) : [];
            let total = T.count(references);
            let label = sizes.length ? `edit, ${sizes.length} image${sizes.length > 1 ? 's' : ''}` : 'text to image';
            let lines = [
                `Reference tokens: ${total.toLocaleString()} of ${T.budget.toLocaleString()} (one per 32x32 px, each image at most 4096x4096)`,
                ...references.map(([rw, rh], i) => `@image${i + 1}: ${sizes[i][0]}x${sizes[i][1]} -> ${rw}x${rh} = ${(Math.floor(rw / 32) * Math.floor(rh / 32)).toLocaleString()} tokens`),
                `Result ${w}x${h}: ${(Math.floor(w / 16) * Math.floor(h / 16)).toLocaleString()} image tokens`,
            ];
            if (!advanced && sizes.length) {
                lines.push('Turn on Ideogram 4.6 Advanced to send the images to the model.');
            }
            return { estimate: { total, budget: T.budget, sageLimit: Infinity, approximate, width: w, height: h, frames: 1, seconds: 0, detail: `${w}×${h} · ${label}` }, label, lines };
        },
    });
});

/** Sequential prompt batches for Ideogram 4.6, with the same captured settings and attached images. */
class Ideogram46UI {
    constructor() {
        this.prompts = [];
        this.running = false;
        postParamBuildSteps.push(() => this.install());
    }

    element(tag, className, text) {
        let elem = document.createElement(tag);
        elem.className = className || '';
        if (text != null) {
            elem.textContent = text;
        }
        return elem;
    }

    button(label, action, parent) {
        let button = this.element('button', 'btn btn-secondary ideogram46-button', label);
        button.type = 'button';
        button.addEventListener('click', action);
        parent.appendChild(button);
        return button;
    }

    install() {
        this.listInput = document.getElementById('input_ideogrampromptlist');
        if (!this.listInput || this.listInput.dataset.ideogram46Ready) {
            return;
        }
        this.listInput.dataset.ideogram46Ready = 'true';
        this.listInput.hidden = true;
        let style = this.element('style', '', `.ideogram46-batch { width: 100%; margin-top: .6rem; }
.ideogram46-help { font-size: .87rem; line-height: 1.4; opacity: .9; margin: .4rem 0 .7rem; }
.ideogram46-toolbar { display: flex; flex-wrap: wrap; gap: .35rem; margin: .65rem 0; }
.ideogram46-button { font-size: .8rem; padding: .3rem .5rem; }
.ideogram46-description { width: 100%; box-sizing: border-box; margin: .25rem 0; min-height: 4.5rem; resize: vertical; padding: .4rem; }
.ideogram46-prompt-row { border-top: 1px solid #71809666; padding: .6rem 0; }
.ideogram46-batch-status { font-size: .86rem; line-height: 1.4; margin-top: .5rem; }
.ideogram46-batch [hidden] { display: none !important; }`);
        document.head.appendChild(style);
        this.batch = this.element('div', 'ideogram46-batch');
        this.listInput.after(this.batch);
        this.batch.appendChild(this.element('p', 'ideogram46-help', 'Generate a series with the same settings and attached images. The main prompt runs first, followed by these extra prompts. Each .txt file is one prompt; with the magic prompt on, a few words per prompt are enough.'));
        this.promptRows = this.element('div', 'ideogram46-prompt-rows');
        this.batch.appendChild(this.promptRows);
        let toolbar = this.element('div', 'ideogram46-toolbar');
        this.batch.appendChild(toolbar);
        this.button('Add prompt', () => {
            this.prompts.push({name: `Prompt ${this.prompts.length + 2}`, text: ''});
            this.savePrompts();
        }, toolbar);
        for (let folder of [false, true]) {
            let picker = this.element('input', '');
            picker.type = 'file'; picker.multiple = true; picker.accept = '.txt'; picker.hidden = true;
            picker.setAttribute('aria-label', folder ? 'Import prompt folder' : 'Import prompt text files');
            if (folder) {
                picker.setAttribute('webkitdirectory', '');
            }
            picker.addEventListener('change', async () => {
                let files = [...picker.files].filter(f => /\.txt$/i.test(f.name)).sort((a, b) => (a.webkitRelativePath || a.name).localeCompare(b.webkitRelativePath || b.name, undefined, {numeric: true}));
                if (files.length + this.prompts.length > 63) {
                    this.batchStatus.textContent = 'Import at most 63 extra prompts per batch.';
                    return;
                }
                for (let file of files) {
                    let text = (await file.text()).replace(/^﻿/, '').trim();
                    if (text) {
                        this.prompts.push({name: file.name, text});
                    }
                }
                picker.value = '';
                this.savePrompts();
            });
            this.batch.appendChild(picker);
            this.button(folder ? 'Import folder' : 'Import .txt', () => picker.click(), toolbar);
        }
        this.button('Clear extra prompts', () => {
            this.prompts = []; this.savePrompts();
        }, toolbar);
        this.batchRun = this.button('Generate prompt batch', () => this.runBatch(), toolbar);
        this.batchRun.classList.replace('btn-secondary', 'btn-primary');
        this.batchStop = this.button('Stop after current', () => {
            this.stopRequested = true;
            this.batchStop.disabled = true;
            this.batchStatus.textContent = 'Stopping after the current prompt finishes.';
        }, toolbar);
        this.batchStop.disabled = true;
        this.batchStatus = this.element('div', 'ideogram46-batch-status');
        this.batchStatus.setAttribute('role', 'status');
        this.batch.appendChild(this.batchStatus);
        this.listInput.addEventListener('change', () => {
            if (!this.savingPrompts) {
                this.readPrompts();
            }
        });
        this.readPrompts();
    }

    readPrompts() {
        try {
            let data = JSON.parse(this.listInput.value || '[]');
            if (!Array.isArray(data) || data.some(p => typeof p.text != 'string')) {
                throw new Error('Expected a list of prompts.');
            }
            this.prompts = data;
            this.renderPrompts();
        }
        catch (error) {
            this.batchStatus.textContent = `Prompt list: ${error.message}`;
        }
    }

    savePrompts(render = true) {
        this.savingPrompts = true;
        this.listInput.value = JSON.stringify(this.prompts);
        this.listInput.dispatchEvent(new Event('input', {bubbles: true}));
        this.listInput.dispatchEvent(new Event('change', {bubbles: true}));
        this.savingPrompts = false;
        if (render) {
            this.renderPrompts();
        }
    }

    renderPrompts() {
        this.promptRows.replaceChildren();
        for (let [i, prompt] of this.prompts.entries()) {
            let row = this.element('div', 'ideogram46-prompt-row');
            row.appendChild(this.element('strong', '', prompt.name || `Prompt ${i + 2}`));
            let text = this.element('textarea', 'ideogram46-description');
            text.value = prompt.text;
            text.rows = 3;
            text.setAttribute('aria-label', `Extra prompt ${i + 1}`);
            text.addEventListener('input', () => {
                prompt.text = text.value; this.savePrompts(false);
            });
            row.appendChild(text);
            this.button('Remove prompt', () => {
                this.prompts.splice(i, 1); this.savePrompts();
            }, row);
            this.promptRows.appendChild(row);
        }
    }

    async runBatch() {
        if (this.running) {
            return;
        }
        // Selected (not applied) presets are merged on the server after these values,
        // so a preset with its own prompt would replace every batch prompt.
        if (currentPresets.some(p => typeof p.param_map?.prompt == 'string' && !p.param_map.prompt.includes('{value}'))) {
            this.batchStatus.textContent = 'A selected preset sets its own prompt and would replace every batch prompt. Use Direct Apply on the preset (or Apply in the Presets tab) and run the batch again.';
            return;
        }
        let captured = getGenInput();
        let prompts = [captured.prompt || '', ...this.prompts.map(p => p.text)].filter(p => p.trim());
        if (!captured.ideogramadvanced || !ideogram46ModelSelected() || !prompts.length || prompts.length > 64) {
            this.batchStatus.textContent = 'Select an Ideogram 4.6 model, turn on Ideogram 4.6 Advanced and enter between 1 and 64 prompts.';
            return;
        }
        // Reuse native progress, history and image display while isolating the batch's websocket.
        class PromptBatchHandler extends GenerateHandler {
            constructor() {
                super(); this.validateModel = false; this.first = true;
            }
            getGenInput() { return this.nextInput; }
            beforeGenRun() { num_waiting_gens += Number(this.nextInput.images || 1); }
            resetBatchIfNeeded() {
                if (this.first) { super.resetBatchIfNeeded(); this.first = false; }
            }
            hadError(message) {
                super.hadError(message);
                let reject = this.reject; this.resolve = this.reject = null;
                reject?.(new Error(message));
            }
            internalHandleData(...args) {
                super.internalHandleData(...args);
                if (args[0].socket_intention == 'close') {
                    let resolve = this.resolve; this.resolve = this.reject = null; resolve?.();
                }
            }
            one(input) {
                this.nextInput = input;
                return new Promise((resolve, reject) => {
                    this.resolve = resolve; this.reject = reject; this.doGenerate();
                });
            }
        }
        this.running = true;
        this.stopRequested = false;
        this.batchRun.disabled = true;
        this.batchStop.disabled = false;
        let handler = new PromptBatchHandler();
        let completed = 0;
        try {
            for (let prompt of prompts) {
                if (this.stopRequested) {
                    break;
                }
                this.batchStatus.textContent = `Generating prompt ${completed + 1} of ${prompts.length}…`;
                await handler.one({...captured, prompt});
                completed++;
            }
            this.batchStatus.textContent = `${this.stopRequested ? 'Stopped' : 'Complete'}: ${completed} of ${prompts.length} prompts generated.`;
        }
        catch (error) {
            this.batchStatus.textContent = `Batch stopped at prompt ${completed + 1}: ${error.message}`;
        }
        finally {
            this.running = false;
            this.batchRun.disabled = false;
            this.batchStop.disabled = true;
        }
    }
}

let ideogram46UI = new Ideogram46UI();
