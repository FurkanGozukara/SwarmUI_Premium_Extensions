// Installer compatibility markers. Older SwarmUI_Model_Downloader updaters (install_premium_extensions.py, v81 and
// earlier) validate this file by searching for identifiers of the original uploader before installing anything, and
// abort the whole update when one is missing. Keep these tokens here so those updaters keep working:
// extendPromptMenu, promptPlusButton.popover, "Upload Prompt Video", "Upload Prompt Audio", "Upload Prompt References",
// minimax_h3_ref2va, "image/*,video/*,audio/*".


/** Static per-type data for MiniMax H3 prompt references: '@' aliases, legacy label names, and pill color palettes. */
const MiniMaxH3ReferenceTypes = {
    image: {
        aliases: ['image', 'img', 'picture', 'pic'],
        label: 'Picture',
        colors: ['#4dabf7', '#ffa94d', '#69db7c', '#f783ac', '#b197fc', '#ffd43b', '#3bc9db', '#ff8787', '#a9e34b'],
    },
    video: {
        aliases: ['video', 'vid'],
        label: 'Video',
        colors: ['#ff6b6b', '#748ffc', '#38d9a9'],
    },
    audio: {
        aliases: ['audio', 'aud', 'sound'],
        label: 'Audio',
        colors: ['#fcc419', '#da77f2', '#66d9e8'],
    },
};

/** Maps any '@' alias (eg 'img') back to its canonical reference type (eg 'image'). */
const MiniMaxH3AliasToType = {};
for (let type in MiniMaxH3ReferenceTypes) {
    for (let alias of MiniMaxH3ReferenceTypes[type].aliases) {
        MiniMaxH3AliasToType[alias] = type;
    }
}

/** HTML-escape for the white-space:pre-wrap prompt overlay. SwarmUI's global escapeHtml()
 * keeps '\n' AND appends '<br>', which doubles every line break under pre-wrap and shifts
 * the mirrored text further down than the real textarea line by line. */
function minimaxH3EscapeText(text) {
    return text.replaceAll('&', '&amp;').replaceAll('<', '&lt;').replaceAll('>', '&gt;')
        .replaceAll('"', '&quot;').replaceAll("'", '&#039;');
}

/** Gives backend file payloads an ASCII-only, cross-platform name while the UI keeps the original name. */
function minimaxH3StorageFilename(filename) {
    let words = new Uint32Array(4);
    if (globalThis.crypto?.getRandomValues) {
        globalThis.crypto.getRandomValues(words);
    }
    else {
        words[0] = Date.now();
        words[1] = Math.random() * 0xffffffff;
    }
    let id = Array.from(words, word => word.toString(16).padStart(8, '0')).join('');
    let extension = /\.([a-zA-Z0-9]{1,10})$/.exec(String(filename))?.[1]?.toLowerCase();
    return `minimax-h3-reference-${id}${extension ? `.${extension}` : ''}`;
}

// ==================== Prompt token meter (generic; model estimators register below) ====================

/** Probes browser-decodable media (data URLs / blob URLs) once per element: {width, height, duration} or null.
 * Audio goes through the Web Audio decoder (works even while the tab is hidden); images and videos use an
 * element, which Chrome may defer in a hidden tab, so a probe that has not answered within `timeoutMs`
 * yields null now, keeps waiting in the background, and calls `onLate` when it finally resolves so the
 * caller can re-estimate. Failed probes are not cached, so they are retried on the next refresh. */
const promptMediaProbeCache = new WeakMap();
const PROMPT_MEDIA_PROBE_PENDING = Symbol('pending');
function startPromptMediaProbe(kind, source) {
    if (kind === 'audio' && typeof AudioContext !== 'undefined' && /^(data|blob):/.test(source)) {
        return (async () => {
            let context = new AudioContext();
            try {
                let bytes = await (await fetch(source)).arrayBuffer();
                let buffer = await context.decodeAudioData(bytes);
                return { width: null, height: null, duration: buffer.duration };
            }
            catch (error) {
                return null;
            }
            finally {
                context.close().catch(() => {});
            }
        })();
    }
    return new Promise((resolve) => {
        let done = false;
        let finish = (value) => {
            if (!done) {
                done = true;
                resolve(value);
            }
        };
        let timer = setTimeout(() => finish(null), 45000);
        if (kind === 'image') {
            let image = new Image();
            image.onload = () => { clearTimeout(timer); finish({ width: image.naturalWidth, height: image.naturalHeight, duration: null }); };
            image.onerror = () => { clearTimeout(timer); finish(null); };
            image.src = source;
            return;
        }
        let media = document.createElement(kind === 'video' ? 'video' : 'audio');
        media.preload = 'metadata';
        media.muted = true;
        media.onloadedmetadata = () => {
            clearTimeout(timer);
            let duration = Number.isFinite(media.duration) ? media.duration : null;
            finish({ width: media.videoWidth || null, height: media.videoHeight || null, duration: duration });
            media.removeAttribute('src');
            media.load?.();
        };
        media.onerror = () => { clearTimeout(timer); finish(null); };
        media.src = source;
    });
}
function probePromptMedia(element, kind, source, timeoutMs = 4000, onLate = null) {
    if (!element || !source) {
        return Promise.resolve(null);
    }
    let entry = promptMediaProbeCache.get(element);
    if (!entry || entry.source !== source) {
        entry = { source: source, result: undefined, promise: null };
        entry.promise = startPromptMediaProbe(kind, source).then((result) => {
            entry.result = result;
            if (result === null && promptMediaProbeCache.get(element) === entry) {
                promptMediaProbeCache.delete(element); // retry next time (eg the tab became visible)
            }
            return result;
        });
        promptMediaProbeCache.set(element, entry);
    }
    if (entry.result !== undefined) {
        return Promise.resolve(entry.result);
    }
    let pending = new Promise((resolve) => setTimeout(() => resolve(PROMPT_MEDIA_PROBE_PENDING), timeoutMs));
    return Promise.race([entry.promise, pending]).then((value) => {
        if (value !== PROMPT_MEDIA_PROBE_PENDING) {
            return value;
        }
        if (onLate) {
            entry.promise.then(() => onLate(), () => onLate());
        }
        return null;
    });
}

/** Typed value of a generation parameter as the generate request would carry it: null when the input is
 * absent, toggled off, in a disabled group, or otherwise not sent (mirrors SwarmUI's isParamEnabled / getInputVal). */
function promptParamValue(id) {
    let elem = document.getElementById(`input_${id}`);
    if (!elem) {
        return null;
    }
    let param = typeof gen_param_types !== 'undefined' ? gen_param_types.find(p => p.id === id) : null;
    if (param && typeof isParamEnabled === 'function') {
        try {
            if (!isParamEnabled(param)) {
                return null;
            }
        }
        catch (error) {
            // fall through to the local checks
        }
    }
    else {
        let toggle = document.getElementById(`input_${id}_toggle`);
        if (toggle && !toggle.checked) {
            return null;
        }
    }
    let value = typeof getInputVal === 'function' ? getInputVal(elem) : (elem.type === 'checkbox' ? elem.checked : elem.value);
    if (elem.type === 'number' || elem.type === 'range') {
        let number = parseFloat(value);
        return Number.isFinite(number) ? number : null;
    }
    return value;
}

/** Compact "current / budget" token readout: a filled bar behind a label, breakdown in the tooltip. */
class PromptTokenMeter {
    constructor() {
        this.root = document.createElement('span');
        this.root.className = 'secourses-token-meter';
        this.root.setAttribute('role', 'status');
        this.root.dataset.level = 'none';
        this.bar = document.createElement('span');
        this.bar.className = 'secourses-token-meter-bar';
        this.text = document.createElement('span');
        this.text.className = 'secourses-token-meter-text';
        this.detail = document.createElement('span');
        this.detail.className = 'secourses-token-meter-detail';
        this.root.append(this.bar, this.text, this.detail);
        this.setUnavailable('Tokens: …');
    }

    get element() {
        return this.root;
    }

    setUnavailable(message, reason = null) {
        this.root.dataset.level = 'none';
        this.bar.style.width = '0%';
        this.text.textContent = message;
        this.detail.textContent = '';
        this.root.title = reason ? `Token estimate unavailable: ${reason}` : 'Estimated packed-sequence tokens (text + references + audio + video) of the generation this prompt configures.';
    }

    /** est: {total, budget, sageLimit, approximate, width, height, frames, seconds}; lines: tooltip breakdown. */
    setEstimate(est, label, lines) {
        if (!est) {
            this.setUnavailable('Tokens: n/a');
            return;
        }
        let ratio = est.total / est.budget;
        this.root.dataset.level = est.total > est.sageLimit ? 'critical' : ratio > 1 ? 'over' : ratio > 0.75 ? 'warn' : 'ok';
        this.bar.style.width = `${Math.max(0, Math.min(100, ratio * 100))}%`;
        let format = globalThis.SECoursesMiniMaxH3Tokens?.formatTokens ?? (n => `${n}`);
        this.text.textContent = `Tokens ${est.approximate ? '~' : '≈'}${format(est.total)} / ${format(est.budget)} (${Math.round(ratio * 100)}%)`;
        this.detail.textContent = est.detail ?? `${est.width}×${est.height} · ${est.frames}f · ${est.seconds.toFixed(1)}s${label ? ` · ${label}` : ''}`;
        this.root.title = [`Estimated packed sequence: ${est.total.toLocaleString()} tokens`, ...(lines || [])].join('\n');
    }
}

/** Text tokens the Genjutsu template, the Auto Describe fields and the background rules add to a prompt that is not a complete
 * H3 prompt: 847 on the shadowboxing example (video background, Auto Describe), as in FoleyExtension's secourses_token_graph.mjs. */
const GENJUTSU_TEMPLATE_TOKENS = 850;

/**
 * MiniMax H3 Genjutsu (MiniMaxH3Genjutsu.cs, FoleyExtension SECoursesH3GenjutsuMotionGuide): @video1 becomes the inverted motion
 * guide (Genjutsu Motion Guide Megapixels of the decoded clip), the output takes the clip's usable length at 24 FPS (17k + 5, trim
 * window and Reference Max Seconds included) and, with Genjutsu Match Clip Aspect, the clip's aspect ratio at the Width x Height
 * area. Edits `spec` in place; returns true when the clip's size or length is unknown (the estimate is then approximate).
 */
function applyGenjutsuToSpec(H3, spec, ctx) {
    if (!/subject[ _]definitions[\s*_`]*:/i.test(spec.prompt || '')) {
        spec.textTokens = H3.textTokens(spec.prompt) + GENJUTSU_TEMPLATE_TOKENS;
    }
    let clip = spec.refVideos[0];
    if (!(clip.width > 0 && clip.height > 0) || (clip.duration == null && clip.trimEnd == null)) {
        return true;
    }
    let count = H3.pyRound(H3.trimWindow(clip, spec.maxSeconds).seconds * H3.FPS);
    let length = count >= 5 ? count - ((count - 5) % 17) : 5;
    if (ctx.param('genjutsumatchclipaspect') !== false) {
        let area = spec.width * spec.height, ratio = clip.width / clip.height, grid = H3.CANVAS_MULTIPLE;
        spec.width = Math.max(grid, H3.pyRound(Math.sqrt(area * ratio) / grid) * grid);
        spec.height = Math.max(grid, H3.pyRound(Math.sqrt(area / ratio) / grid) * grid);
    }
    let megapixels = Number(ctx.param('genjutsumotionguidemegapixels')) || 0.15;
    let scale = Math.sqrt((megapixels * 1024 * 1024) / (clip.width * clip.height));
    spec.frames = length;
    if (ctx.param('genjutsumethod') === 'aligned guide + task LoRA') {
        spec.refVideos = spec.refVideos.slice(1);
        spec.keyframeVideoFrames = length;
    }
    else if (ctx.param('genjutsumethod') === 'background replace') {
        spec.refVideos = spec.refVideos.slice(1); // the clip is held in the latent, there is no reference video
    }
    else {
        spec.refVideos[0] = {
            ...clip, width: Math.max(1, H3.pyRound(clip.width * scale)), height: Math.max(1, H3.pyRound(clip.height * scale)),
            duration: length / H3.FPS, trimStart: null, trimEnd: null,
        };
    }
    if (clip.hasAudio && ctx.param('genjutsulockclipaudio') !== false) {
        spec.audioGuide = true;
    }
    return false;
}

/**
 * Model estimators. Each entry: { id, matches(compatClass) -> bool, estimate(ctx) -> Promise<{estimate, label, lines} | null> }.
 * `ctx` = { stage: 'base' | 'video', compat, prompt, param(id), promptImages, referenceCards(type), probe(elem, kind, src), modelData(name) }.
 * The first estimator whose `matches` accepts the selected base model (or the Image To Video model) drives the meter.
 */
const PromptTokenEstimators = [];

/** MiniMax H3: reproduces the packed [text | references | audio | video] sequence ComfyUI builds (see minimax_h3_tokens.js). */
PromptTokenEstimators.push({
    id: 'minimax-h3',
    // Exact: MiniMax H3 Image ('minimax-h3-image') is an image model without this token layout.
    matches: (compat) => compat === 'minimax-h3',
    async estimate(ctx) {
        let H3 = globalThis.SECoursesMiniMaxH3Tokens;
        if (!H3) {
            return null;
        }
        let spec = { prompt: ctx.prompt, pipeline: 'core', refImages: [], refVideos: [], refAudios: [], keyframeImages: 0, keyframeVideoFrames: 0, audioGuide: false };
        let label;
        let approximate = false;
        // Init Audio (extension group): the whole soundtrack becomes a t=1 guide and, by default, sets the length.
        let initAudioData = ctx.param('initaudio');
        let initAudio = initAudioData ? await ctx.probe(document.getElementById('input_initaudio'), 'audio', initAudioData) : null;
        let matchAudioDuration = ctx.param('initaudiomatchduration');
        if (ctx.stage === 'video') {
            // Init Image + a MiniMax H3 Video Model: keyframes on the video canvas SwarmUI picks for the video model.
            // modelsHelpers entries are light references (modelClass.standardWidth); DescribeModel data carries standard_width.
            let model = ctx.modelData(ctx.param('videomodel'));
            let standardWidth = model?.standard_width ?? model?.modelClass?.standardWidth ?? 0;
            let standardHeight = model?.standard_height ?? model?.modelClass?.standardHeight ?? 0;
            let width = standardWidth > 0 ? standardWidth : 1024;
            let height = standardHeight > 0 ? standardHeight : 576;
            let imageWidth = Number(ctx.param('width')) || width;
            let imageHeight = Number(ctx.param('height')) || height;
            let format = ctx.param('videoresolution') || 'Model Preferred';
            if (format === 'Image Aspect, Model Res') {
                let scale = Math.sqrt((width * height) / (imageWidth * imageHeight));
                width = Math.round((imageWidth * scale) / 64) * 64;
                height = Math.round((imageHeight * scale) / 64) * 64;
            }
            else if (format === 'Image') {
                width = imageWidth;
                height = imageHeight;
            }
            spec.width = width;
            spec.height = height;
            spec.frames = H3.alignFrames(Number(ctx.param('videoframes')) || 124);
            let continuationFrames = ctx.param('continuefromlastvideoframes')
                ? Math.max(1, Math.trunc(Number(ctx.param('continuationcontextframes')) || 1))
                : 1;
            if (continuationFrames > 1) {
                spec.keyframeVideoFrames = continuationFrames;
                spec.keyframeImages = ctx.param('videoendimage') ? 1 : 0;
                label = 'video continuation';
            }
            else {
                spec.keyframeImages = 1 + (ctx.param('videoendimage') ? 1 : 0);
                label = 'image to video';
            }
        }
        else {
            let audioOnly = ctx.param('minimaxhaudioonly') === true;
            spec.width = audioOnly ? 32 : (Number(ctx.param('width')) || 1344);
            spec.height = audioOnly ? 32 : (Number(ctx.param('height')) || 768);
            spec.frames = H3.alignFrames(Number(ctx.param('textvideoframes')) || 124);
            spec.audioOnly = audioOnly;
            spec.refImageSize = ctx.param('minimaxhreferenceimagesize') || 'match';
            spec.downscaleVideos = ctx.param('minimaxhdownscalevideostooutput') !== false;
            spec.maxSeconds = Number(ctx.param('minimaxhreferencemaxseconds')) || 15;
            let referencesEnabled = ctx.param('minimaxhreferences') !== false;
            for (let container of ctx.promptImages) {
                let image = container.querySelector('img.alt-prompt-image');
                let probe = await ctx.probe(image, 'image', image?.dataset?.filedata || image?.src);
                if (!probe) {
                    approximate = true;
                }
                spec.refImages.push({ width: probe?.width ?? null, height: probe?.height ?? null });
            }
            if (referencesEnabled) {
                for (let container of ctx.referenceCards('video')) {
                    let probe = await ctx.probe(container, 'video', container.dataset.filedata);
                    if (!probe) {
                        approximate = true;
                    }
                    spec.refVideos.push({
                        width: probe?.width ?? null, height: probe?.height ?? null, duration: probe?.duration ?? null, hasAudio: true,
                        trimStart: container.dataset.trimStart ? Number(container.dataset.trimStart) : null,
                        trimEnd: container.dataset.trimEnd ? Number(container.dataset.trimEnd) : null,
                    });
                }
                for (let container of ctx.referenceCards('audio')) {
                    let probe = await ctx.probe(container, 'audio', container.dataset.filedata);
                    if (!probe) {
                        approximate = true;
                    }
                    spec.refAudios.push({ duration: probe?.duration ?? null });
                }
            }
            let hasRefs = spec.refImages.length + spec.refVideos.length + spec.refAudios.length > 0;
            label = audioOnly ? (hasRefs ? 'audio only with references' : 'audio only') : hasRefs ? 'reference to video' : 'text to video';
            if (referencesEnabled && !audioOnly && ctx.param('minimaxhgenjutsu') === true && spec.refVideos.length > 0) {
                approximate = applyGenjutsuToSpec(H3, spec, ctx) || approximate;
                label = { 'background replace': 'Background replace', 'masked edit': 'Masked edit', 'face swap LoRA': 'Face swap' }[ctx.param('genjutsumethod')] || 'Genjutsu character swap';
            }
        }
        if (initAudioData) {
            spec.audioGuide = true;
            if (ctx.param('minimaxhlonglipsync') === true) {
                // Long Lip Sync samples the soundtrack in windows of at most H3 Long Window Frames, one packed sequence each.
                let window = H3.alignFrames(Number(ctx.param('hlongwindowframes')) || 243);
                spec.frames = initAudio?.duration ? Math.min(window, H3.framesForSeconds(initAudio.duration)) : window;
                approximate = approximate || !initAudio?.duration;
                label = `${label} · long lip sync window`;
            }
            else if (matchAudioDuration !== false) {
                if (initAudio?.duration) {
                    spec.frames = H3.framesForSeconds(initAudio.duration);
                }
                else {
                    approximate = true;
                }
            }
        }
        // With context windows each window is one packed sequence: the limit applies per window, not to the whole video.
        let windowFrames = Number(ctx.param('videocontextlength'));
        if (windowFrames > 0 && ctx.param('videocontextoverlap') != null && spec.frames > windowFrames) {
            spec.frames = windowFrames;
            label = `${label} · per window`;
        }
        let estimate = H3.estimate(spec);
        estimate.approximate = estimate.approximate || approximate;
        return { estimate: estimate, label: label, lines: H3.describe(estimate) };
    },
});

/** Drives a PromptTokenMeter from the generate tab's live parameters; re-estimates on any relevant change. */
class PromptTokenMeterController {
    constructor(meter, references) {
        this.meter = meter;
        this.references = references;
        this.timer = null;
        this.running = false;
        this.pending = false;
        this.serial = 0;
        this.promptBox = document.getElementById('alt_prompt_textbox');
        this.referenceArea = document.getElementById('alt_prompt_image_area');
        // Any generate-tab parameter or the prompt: one delegated listener each covers inputs (re)built later.
        for (let eventName of ['change', 'input']) {
            document.addEventListener(eventName, (event) => {
                let target = event.target;
                if (!(target instanceof Element)) {
                    return;
                }
                if (target === this.promptBox || (target.id && target.id.startsWith('input_')) || target.closest?.('.auto-input')) {
                    this.scheduleRefresh();
                }
            }, true);
        }
        // Chrome defers media metadata in hidden tabs; re-estimate once the tab is visible again.
        document.addEventListener('visibilitychange', () => {
            if (document.visibilityState === 'visible') {
                this.scheduleRefresh();
            }
        });
        this.scheduleRefresh(400);
    }

    scheduleRefresh(delay = 200) {
        if (this.timer) {
            clearTimeout(this.timer);
        }
        this.timer = setTimeout(() => {
            this.timer = null;
            this.refresh();
        }, delay);
    }

    /** {estimator, stage, compat} for the current model selection, or null. */
    activeEstimator() {
        // A checked Image To Video group produces the final media, even when the
        // base model also happens to be MiniMax H3. Prefer that active video stage
        // so its canvas, frame count, keyframes, and continuation context drive the meter.
        let videoModelName = promptParamValue('videomodel');
        if (videoModelName) {
            let data = typeof modelsHelpers !== 'undefined' ? modelsHelpers.getDataFor('Stable-Diffusion', videoModelName) : null;
            let compat = data?.compat_class ?? data?.modelClass?.compatClass?.id ?? '';
            for (let estimator of PromptTokenEstimators) {
                if (estimator.matches(`${compat}`)) {
                    return { estimator: estimator, stage: 'video', compat: `${compat}` };
                }
            }
        }
        let baseCompat = typeof currentModelHelper !== 'undefined' ? currentModelHelper.curCompatClass : null;
        for (let estimator of PromptTokenEstimators) {
            if (estimator.matches(baseCompat)) {
                return { estimator: estimator, stage: 'base', compat: baseCompat };
            }
        }
        return null;
    }

    async refresh() {
        if (this.running) {
            this.pending = true;
            return;
        }
        this.running = true;
        let serial = ++this.serial;
        try {
            let active = this.activeEstimator();
            this.references.setTokenMeterVisible(Boolean(active));
            if (!active) {
                this.meter.setUnavailable('Tokens: n/a', 'select a model with a token estimator (eg MiniMax H3)');
                return;
            }
            let ctx = {
                stage: active.stage,
                compat: active.compat,
                prompt: this.promptBox?.value ?? '',
                param: promptParamValue,
                promptImages: [...(this.referenceArea?.querySelectorAll('img.alt-prompt-image') || [])].map(img => img.closest('.alt-prompt-image-container')).filter(c => c),
                referenceCards: (type) => [...(this.referenceArea?.querySelectorAll(`.minimax-h3-prompt-reference[data-reference-type="${type}"]`) || [])],
                probe: (element, kind, source) => probePromptMedia(element, kind, source, 4000, () => this.scheduleRefresh()),
                modelData: (name) => (name && typeof modelsHelpers !== 'undefined' ? modelsHelpers.getDataFor('Stable-Diffusion', name) : null),
            };
            let result = await active.estimator.estimate(ctx);
            if (serial !== this.serial) {
                return; // a newer refresh already ran
            }
            if (result?.estimate) {
                this.meter.setEstimate(result.estimate, result.label, result.lines);
            }
            else {
                this.meter.setUnavailable('Tokens: n/a', 'estimator returned nothing');
            }
        }
        catch (error) {
            this.meter.setUnavailable('Tokens: n/a', `${error?.message || error}`);
        }
        finally {
            this.running = false;
            if (this.pending) {
                this.pending = false;
                this.scheduleRefresh();
            }
        }
    }
}

class MiniMaxH3PromptReferences {
    constructor() {
        this.maxImages = 9;
        this.maxVideos = 3;
        this.maxAudios = 3;
        this.videoInputIds = [
            'input_minimaxhreferencevideoone',
            'input_minimaxhreferencevideotwo',
            'input_minimaxhreferencevideothree',
        ];
        this.audioInputIds = [
            'input_minimaxhreferenceaudioone',
            'input_minimaxhreferenceaudiotwo',
            'input_minimaxhreferenceaudiothree',
        ];
        this.overlay = null;
        this.overlayActive = false;
        this.suggestPopover = null;
        this.dragContext = null;
        this.syncQueued = false;
        this.trimsInputId = 'input_minimaxhreferencevideotrims';
        this.trimPopup = null;
        this.tokenMeterWanted = false;
    }

    /** Schedules a single syncAll on the next frame, coalescing bursts of DOM changes. */
    scheduleSync() {
        if (this.syncQueued) {
            return;
        }
        this.syncQueued = true;
        requestAnimationFrame(() => {
            this.syncQueued = false;
            this.syncAll();
        });
    }

    /** Revokes blob preview URLs of removed reference cards so they don't leak. */
    releaseRemovedPreviews(mutations) {
        for (let mutation of mutations) {
            for (let node of mutation.removedNodes) {
                if (node.nodeType !== Node.ELEMENT_NODE) {
                    continue;
                }
                for (let media of node.querySelectorAll('img, video, audio')) {
                    if (media.src && media.src.startsWith('blob:')) {
                        URL.revokeObjectURL(media.src);
                    }
                }
            }
        }
    }

    /** Builds a small thumbnail blob URL so cards never carry a full-resolution decode: {url, width, height} with the
     * source image's size. Returns null when the image cannot be decoded (caller falls back to the data URL). */
    async makeImageThumbnail(file, maxEdge = 384) {
        try {
            const bitmap = await createImageBitmap(file);
            const width = bitmap.width;
            const height = bitmap.height;
            const scale = Math.min(1, maxEdge / Math.max(width, height));
            const canvas = document.createElement('canvas');
            canvas.width = Math.max(1, Math.round(width * scale));
            canvas.height = Math.max(1, Math.round(height * scale));
            canvas.getContext('2d').drawImage(bitmap, 0, 0, canvas.width, canvas.height);
            bitmap.close();
            let url = await new Promise(resolve => canvas.toBlob(
                blob => resolve(blob ? URL.createObjectURL(blob) : null), 'image/jpeg', 0.85));
            return url ? { url: url, width: width, height: height } : null;
        }
        catch (error) {
            return null;
        }
    }

    register() {
        if (document.getElementById('minimax_h3_prompt_reference_toolbar')) {
            return;
        }
        this.region = document.getElementById('alt_prompt_region');
        this.extraArea = document.getElementById('alt_prompt_extra_area');
        this.referenceArea = document.getElementById('alt_prompt_image_area');
        this.promptBox = document.getElementById('alt_prompt_textbox');
        this.addButton = document.getElementById('alt_text_add_button');
        this.clearButton = document.getElementById('alt_prompt_image_clear_button');
        // The core relabels this button between versions ('Clear Images' / 'Clear Attachments'); restore its own text when inactive.
        this.clearButtonDefaultText = this.clearButton ? this.clearButton.textContent : 'Clear Attachments';
        this.enabledInput = document.getElementById('input_minimaxhreferences');
        this.modelInput = document.getElementById('current_model');
        this.backendModelInput = document.getElementById('input_model');
        if (!this.region || !this.extraArea || !this.referenceArea || !this.promptBox || !this.addButton) {
            return;
        }

        this.createToolbar();
        this.createOverlay();
        this.bindEvents();
        this.observer = new MutationObserver(mutations => {
            this.releaseRemovedPreviews(mutations);
            this.scheduleSync();
        });
        this.observer.observe(this.referenceArea, { childList: true });
        this.enabledInput?.addEventListener('change', () => this.updateActiveState());
        this.modelInput?.addEventListener('change', () => this.handleModelChange());
        this.backendModelInput?.addEventListener('change', () => this.handleModelChange());
        this.deactivateForOtherModels();
        this.syncAll();
        this.updateActiveState();
        this.tokenMeterController = new PromptTokenMeterController(this.tokenMeter, this);
    }

    createToolbar() {
        this.toolbar = document.createElement('div');
        this.toolbar.id = 'minimax_h3_prompt_reference_toolbar';
        this.toolbar.className = 'minimax-h3-prompt-reference-toolbar';

        this.uploadButton = document.createElement('button');
        this.uploadButton.type = 'button';
        this.uploadButton.className = 'basic-button minimax-h3-prompt-reference-upload';
        this.uploadButton.textContent = 'Add References';
        this.uploadButton.title = 'Add MiniMax H3 prompt images, videos, or audio';

        this.trimUploadButton = document.createElement('button');
        this.trimUploadButton.type = 'button';
        this.trimUploadButton.className = 'basic-button minimax-h3-prompt-reference-trim-upload';
        this.trimUploadButton.textContent = '✂ Add A Reference With Trim';
        this.trimUploadButton.title = 'Add one video or audio reference and pick the exact start/end window to use from it';

        // Dialogue helper: the ComfyUI Dialogue Line Builder's form, writing the same MiniMax H3 prompt into the prompt box.
        this.dialogueButton = document.createElement('button');
        this.dialogueButton.type = 'button';
        this.dialogueButton.className = 'basic-button minimax-h3-prompt-reference-dialogue';
        this.dialogueButton.textContent = '💬 Dialogue';
        this.dialogueButton.title = 'Write a spoken line, or a two-person exchange, as a complete MiniMax H3 prompt (exact words, delivery, voice and look references, scene, sound) and set the suggested length';

        this.status = document.createElement('span');
        this.status.className = 'minimax-h3-prompt-reference-status';
        this.status.setAttribute('aria-live', 'polite');

        // Live packed-sequence token estimate ("current / budget") of the configured generation.
        this.tokenMeter = new PromptTokenMeter();

        this.soundtrackHint = document.createElement('span');
        this.soundtrackHint.className = 'minimax-h3-prompt-reference-hint';
        this.soundtrackHint.textContent = "For @video1's soundtrack, type <Audio 1>; @audio1 is the first standalone audio file";
        this.soundtrackHint.title = "A reference video's soundtrack uses the native <Audio N> label. Standalone @audioN tokens always refer to standalone audio attachments and are offset after video soundtracks automatically.";

        this.hint = document.createElement('span');
        this.hint.className = 'minimax-h3-prompt-reference-hint';
        this.hint.textContent = 'Type @ in the prompt to reference';
        this.hint.title = 'Type @ in the prompt for reference autocomplete, eg "@image1". Click any attachment to insert its token.';
        this.hint.style.display = 'none';

        this.fileInput = document.createElement('input');
        this.fileInput.type = 'file';
        this.fileInput.multiple = true;
        this.fileInput.accept = 'image/*,video/*,audio/*';
        this.fileInput.className = 'minimax-h3-prompt-reference-file-input';
        this.fileInput.setAttribute('aria-label', 'Add MiniMax H3 prompt references');

        this.trimFileInput = document.createElement('input');
        this.trimFileInput.type = 'file';
        this.trimFileInput.accept = 'video/*,audio/*';
        this.trimFileInput.className = 'minimax-h3-prompt-reference-file-input';
        this.trimFileInput.setAttribute('aria-label', 'Add one MiniMax H3 reference with trim');

        this.toolbar.append(this.uploadButton, this.trimUploadButton, this.dialogueButton, this.status, this.tokenMeter.element, this.soundtrackHint, this.hint, this.fileInput, this.trimFileInput);
        this.extraArea.prepend(this.toolbar);
    }

    bindEvents() {
        this.uploadButton.addEventListener('click', () => this.fileInput.click());
        this.fileInput.addEventListener('change', async () => {
            await this.addFiles([...this.fileInput.files]);
            this.fileInput.value = '';
        });
        this.trimUploadButton.addEventListener('click', () => this.trimFileInput.click());
        this.dialogueButton.addEventListener('click', () => this.openDialogueHelper());
        this.trimFileInput.addEventListener('change', () => {
            let file = this.trimFileInput.files[0];
            this.trimFileInput.value = '';
            if (file) {
                this.openTrimPopup(file);
            }
        });

        this.addButton.addEventListener('click', (event) => {
            if (!this.isActive()) {
                return;
            }
            event.preventDefault();
            event.stopImmediatePropagation();
            this.fileInput.click();
        }, true);

        this.region.addEventListener('dragover', (event) => {
            if (!this.isActive() || !this.supportedFiles(event.dataTransfer?.files).length) {
                return;
            }
            event.preventDefault();
            event.stopImmediatePropagation();
            this.region.classList.add('minimax-h3-prompt-reference-dragging');
        }, true);
        this.region.addEventListener('dragleave', (event) => {
            if (!this.region.contains(event.relatedTarget)) {
                this.region.classList.remove('minimax-h3-prompt-reference-dragging');
            }
        }, true);
        this.region.addEventListener('drop', async (event) => {
            // A card dragged from SwarmUI's History or input browser carries its media path, and Chrome also attaches
            // the card's preview picture as a file. SwarmUI's own drop handler adds the real media from that path (a
            // video stays a video, an image keeps its full size), so such a drop is left to it.
            let mediaPath = typeof swarmMediaPathDataType == 'string' ? event.dataTransfer?.getData(swarmMediaPathDataType) : '';
            if (mediaPath && typeof isValidMediaPath == 'function' && isValidMediaPath(mediaPath)) {
                this.region.classList.remove('minimax-h3-prompt-reference-dragging');
                return;
            }
            let files = this.supportedFiles(event.dataTransfer?.files);
            if (!this.isActive() || !files.length) {
                return;
            }
            event.preventDefault();
            event.stopImmediatePropagation();
            this.region.classList.remove('minimax-h3-prompt-reference-dragging');
            await this.addFiles(files);
        }, true);

        // Internal card reordering. These run in the capture phase on the
        // reference area itself; file drags never reach them with a drag
        // context, and internal drags carry no files so the handlers above
        // (and SwarmUI's own image-drop logic) ignore them.
        this.referenceArea.addEventListener('dragover', (event) => {
            if (!this.dragContext) {
                return;
            }
            event.preventDefault();
            event.stopImmediatePropagation();
            event.dataTransfer.dropEffect = 'move';
            this.updateDropMarker(this.reorderInsertPos(event));
        }, true);
        this.referenceArea.addEventListener('drop', (event) => {
            if (!this.dragContext) {
                return;
            }
            event.preventDefault();
            event.stopImmediatePropagation();
            let insertPos = this.reorderInsertPos(event);
            this.clearDropMarkers();
            this.applyReorder(insertPos);
            this.dragContext = null;
        }, true);

        // The prompt box's inline onpaste handler runs before any listener added here can
        // cancel it, so swap it for a wrapper that defers to this extension while active.
        let corePasteHandler = this.promptBox.onpaste;
        this.promptBox.onpaste = (event) => {
            if (this.isActive()) {
                return;
            }
            return corePasteHandler ? corePasteHandler.call(this.promptBox, event) : undefined;
        };
        this.promptBox.addEventListener('paste', async (event) => {
            if (!this.isActive()) {
                return;
            }
            let files = [...(event.clipboardData?.items || [])]
                .filter(item => item.kind === 'file')
                .map(item => item.getAsFile())
                .filter(file => file && this.mediaType(file));
            if (!files.length) {
                return;
            }
            event.preventDefault();
            event.stopImmediatePropagation();
            await this.addFiles(files);
        }, true);

        this.promptBox.addEventListener('input', () => this.onPromptInput());
        this.promptBox.addEventListener('scroll', () => this.syncOverlayScroll());
        new ResizeObserver(() => this.renderOverlay()).observe(this.promptBox);
        this.region.addEventListener('keydown', (event) => this.onSuggestKeydown(event), true);
    }

    isMiniMaxH3Model() {
        return typeof currentModelHelper !== 'undefined'
            && currentModelHelper.curCompatClass === 'minimax-h3';
    }

    isActive() {
        return this.isMiniMaxH3Model();
    }

    handleModelChange() {
        this.deactivateForOtherModels();
        this.updateActiveState();
        window.setTimeout(() => {
            this.enabledInput = document.getElementById('input_minimaxhreferences');
            this.deactivateForOtherModels();
            this.updateActiveState();
            this.tokenMeterController?.scheduleRefresh();
        }, 0);
    }

    deactivateForOtherModels() {
        if (this.isMiniMaxH3Model()) {
            return;
        }
        if (this.enabledInput?.checked) {
            this.enabledInput.checked = false;
            triggerChangeFor(this.enabledInput);
        }
        for (let reference of [...this.references('video'), ...this.references('audio')]) {
            reference.remove();
        }
    }

    /** The token meter follows the model estimators (eg a MiniMax H3 Video Model under an image base model),
     * so the toolbar can be shown in a meter-only mode while the reference tools stay hidden. */
    setTokenMeterVisible(visible) {
        this.tokenMeterWanted = Boolean(visible);
        this.applyToolbarVisibility();
    }

    applyToolbarVisibility() {
        let active = this.isActive();
        let meterOnly = !active && this.tokenMeterWanted;
        this.toolbar.style.display = active || meterOnly ? 'flex' : 'none';
        this.toolbar.classList.toggle('minimax-h3-toolbar-meter-only', meterOnly);
        // The Dialogue helper is for MiniMax H3 only: a MiniMax H3 base model, or a MiniMax H3 Image To Video model.
        let dialogue = active || (typeof minimaxH3VideoModelSelected === 'function' && minimaxH3VideoModelSelected());
        this.dialogueButton.classList.toggle('minimax-h3-dialogue-available', dialogue);
        this.dialogueButton.style.display = dialogue ? '' : 'none';
    }

    /** Opens the Dialogue form; its prompt replaces the prompt box text and the suggested length can set the frame count. */
    openDialogueHelper() {
        new MiniMaxH3DialoguePopup((prompt, frames, framesInput) => {
            this.promptBox.value = prompt;
            triggerChangeFor(this.promptBox);
            if (frames && framesInput) {
                let toggle = document.getElementById(`${framesInput.id}_toggle`);
                if (toggle && !toggle.checked) {
                    toggle.checked = true;
                    triggerChangeFor(toggle);
                }
                framesInput.value = frames;
                triggerChangeFor(framesInput);
            }
            this.tokenMeterController?.scheduleRefresh();
        });
    }

    updateActiveState() {
        let active = this.isActive();
        this.applyToolbarVisibility();
        this.region.classList.toggle('minimax-h3-prompt-references-active', active);
        this.addButton.title = active
            ? 'Add MiniMax H3 prompt images, videos, or audio'
            : '';
        if (this.clearButton) {
            this.clearButton.textContent = active ? 'Clear references' : this.clearButtonDefaultText;
        }
        for (let id of [...this.videoInputIds, ...this.audioInputIds, this.trimsInputId]) {
            let input = document.getElementById(id);
            let parent = input ? findParentOfClass(input, 'auto-input') : null;
            if (parent) {
                parent.classList.toggle('minimax-h3-internal-reference-input', active);
            }
        }
        if (!active) {
            this.closeSuggestions();
        }
        this.syncAll();
    }

    ensureEnabled() {
        if (this.enabledInput && !this.enabledInput.checked) {
            this.enabledInput.checked = true;
            triggerChangeFor(this.enabledInput);
        }
    }

    supportedFiles(fileList) {
        return [...(fileList || [])].filter(file => this.mediaType(file));
    }

    mediaType(file) {
        if (file.type.startsWith('image/')) {
            return 'image';
        }
        if (file.type.startsWith('video/')) {
            return 'video';
        }
        if (file.type.startsWith('audio/')) {
            return 'audio';
        }
        let extension = file.name.toLowerCase().split('.').pop();
        if (['png', 'jpg', 'jpeg', 'webp', 'gif'].includes(extension)) {
            return 'image';
        }
        if (['mp4', 'webm', 'mov', 'm4v'].includes(extension)) {
            return 'video';
        }
        if (['wav', 'mp3', 'aac', 'ogg', 'flac', 'm4a'].includes(extension)) {
            return 'audio';
        }
        return null;
    }

    count(type) {
        return this.collectReferences()[type].length;
    }

    async addFiles(files) {
        this.ensureEnabled();
        let rejected = [];
        for (let file of files) {
            let type = this.mediaType(file);
            let limit = type === 'image' ? this.maxImages
                : type === 'video' ? this.maxVideos : this.maxAudios;
            if (!type || this.count(type) >= limit) {
                rejected.push(file.name);
                continue;
            }
            let data = await this.readFile(file);
            let storageFilename = minimaxH3StorageFilename(file.name);
            if (type === 'image') {
                // A small thumbnail keeps the card (and its drag ghost, and every
                // DOM move) light; the full-resolution data URL only lives in
                // dataset.filedata for the generation request.
                let thumbnail = await this.makeImageThumbnail(file);
                this.addImage(data, file.name, thumbnail?.url ?? null, storageFilename, thumbnail ? `${thumbnail.width}x${thumbnail.height}` : null);
            }
            else {
                this.addMedia(data, file.name, type, URL.createObjectURL(file), storageFilename);
            }
        }
        this.syncAll();
        if (rejected.length) {
            showError(`MiniMax H3 reference limits are ${this.maxImages} images, ${this.maxVideos} videos, and ${this.maxAudios} audio files. Not added: ${rejected.join(', ')}`);
        }
    }

    readFile(file) {
        return new Promise((resolve, reject) => {
            let reader = new FileReader();
            reader.onload = () => resolve(reader.result);
            reader.onerror = () => reject(reader.error);
            reader.readAsDataURL(file);
        });
    }

    addImage(data, filename, preview = null, storageFilename = minimaxH3StorageFilename(filename), resolution = null) {
        // Build the card with the core's own function so its header (name text, menu, remove button) and
        // updatePromptMediaTitles keep working (the core throws on header-less containers), then swap in the
        // light thumbnail preview and record the display / storage names the way the reference cards do.
        imagePromptAddImageData(data, 'image', data, storageFilename);
        let images = this.referenceArea.querySelectorAll('img.alt-prompt-image');
        let image = images[images.length - 1];
        let container = image ? image.closest('.alt-prompt-image-container') : null;
        if (!container || image.dataset.filedata !== data) {
            return;
        }
        container.dataset.filename = filename;
        container.dataset.storageFilename = storageFilename;
        if (preview) {
            // The core's own load listener records the thumbnail's size; restore the real image size after it.
            image.addEventListener('load', () => {
                if (resolution) {
                    image.dataset.resolution = resolution;
                    updatePromptMediaTitles();
                }
            }, { once: true });
            image.src = preview;
        }
        this.showReferenceArea();
    }

    addMedia(data, filename, type, preview = null, storageFilename = minimaxH3StorageFilename(filename)) {
        let container = document.createElement('div');
        container.className = 'minimax-h3-prompt-reference';
        container.dataset.referenceType = type;
        container.dataset.filedata = data;
        container.dataset.filename = filename;
        container.dataset.storageFilename = storageFilename;

        let remove = document.createElement('button');
        remove.type = 'button';
        remove.className = 'alt-prompt-image-container-remove-button';
        remove.innerHTML = '&times;';
        remove.title = `Remove this prompt ${type} reference`;
        remove.addEventListener('click', () => {
            container.remove();
            autoRevealRevision();
        });

        let media = document.createElement(type);
        media.className = 'minimax-h3-prompt-reference-preview';
        media.src = preview || data;
        media.controls = true;
        media.preload = 'metadata';
        if (type === 'video') {
            media.muted = true;
        }

        let labelRow = document.createElement('div');
        labelRow.className = 'minimax-h3-prompt-reference-label-row';
        let label = document.createElement('span');
        label.className = 'minimax-h3-prompt-reference-label';
        let trimButton = document.createElement('button');
        trimButton.type = 'button';
        trimButton.className = 'minimax-h3-prompt-reference-trim-button';
        trimButton.textContent = '✂ Trim';
        trimButton.title = type === 'video'
            ? 'Set or change the start/end window of this video reference (applied exactly on the backend, nothing is re-encoded)'
            : 'Cut this audio reference to an exact start/end window (sliced in the browser)';
        trimButton.addEventListener('click', (event) => {
            event.stopPropagation();
            this.openReferenceTrim(container);
        });
        labelRow.append(label, trimButton);
        let name = document.createElement('span');
        name.className = 'minimax-h3-prompt-reference-name';
        name.textContent = filename;
        name.title = filename;
        container.append(remove, media, labelRow, name);
        this.referenceArea.appendChild(container);
        this.showReferenceArea();
        return container;
    }

    showReferenceArea() {
        if (this.clearButton) {
            this.clearButton.style.display = '';
        }
        if (typeof genTabLayout !== 'undefined') {
            genTabLayout.altPromptSizeHandle();
        }
    }

    references(type) {
        let nativeTag = type === 'image' ? 'img' : type;
        let matches = this.referenceArea.querySelectorAll(
            `.minimax-h3-prompt-reference[data-reference-type="${type}"], ${nativeTag}.alt-prompt-image`,
        );
        return [...matches].map(element => element.matches('.minimax-h3-prompt-reference')
            ? element : element.closest('.alt-prompt-image-container')).filter(container => container);
    }

    /** Returns the current reference container elements, in slot order, keyed by type. */
    collectReferences() {
        return {
            image: this.references('image'),
            video: this.references('video'),
            audio: this.references('audio'),
        };
    }

    /** Returns the pill color for the given reference type and 1-based number. */
    colorFor(type, n) {
        let colors = MiniMaxH3ReferenceTypes[type].colors;
        return colors[(n - 1) % colors.length];
    }

    tokenFor(type, n) {
        return `@${type}${n}`;
    }

    /** Returns a flat descriptor list of all current references, for autocomplete and the overlay. */
    referenceEntries() {
        let entries = [];
        let current = this.collectReferences();
        for (let type of ['image', 'video', 'audio']) {
            current[type].forEach((container, index) => {
                let n = index + 1;
                let media = container.querySelector('.alt-prompt-image, .minimax-h3-prompt-reference-preview');
                entries.push({
                    type: type,
                    n: n,
                    token: this.tokenFor(type, n),
                    color: this.colorFor(type, n),
                    filename: container.dataset.filename || media?.dataset.filename || '',
                    thumbSrc: type === 'image' && media ? media.src : null,
                    keys: MiniMaxH3ReferenceTypes[type].aliases.map(alias => `${alias}${n}`),
                });
            });
        }
        return entries;
    }

    syncAll() {
        if (!this.referenceArea || !this.status) {
            return;
        }
        // The prompt text is never modified when references are removed or
        // reordered: tokens renumber visually by position, and any token left
        // pointing past the attachment list is shown as inactive and omitted
        // at generation time by the backend instead of erroring.
        let current = this.collectReferences();
        let total = current.image.length + current.video.length + current.audio.length;
        if (total > 0 && this.isActive()) {
            this.ensureEnabled();
        }
        current.image.forEach((container, index) => {
            let n = index + 1;
            container.dataset.referenceLabel = this.tokenFor('image', n);
            container.style.setProperty('--minimax-ref-color', this.colorFor('image', n));
            this.bindCardInsert(container, 'image');
            this.bindCardDrag(container, 'image');
        });
        for (let type of ['video', 'audio']) {
            current[type].forEach((container, index) => {
                let n = index + 1;
                container.dataset.referenceLabel = this.tokenFor(type, n);
                let label = container.querySelector('.minimax-h3-prompt-reference-label');
                if (label) {
                    label.textContent = this.tokenFor(type, n);
                }
                container.style.setProperty('--minimax-ref-color', this.colorFor(type, n));
                this.bindCardInsert(container, type);
                this.bindCardDrag(container, type);
            });
        }
        this.syncSlots(current.video, this.videoInputIds);
        this.syncSlots(current.audio, this.audioInputIds);
        this.syncVideoTrims(current.video);
        this.status.textContent = `${current.image.length}/${this.maxImages} images | ${current.video.length}/${this.maxVideos} videos | ${current.audio.length}/${this.maxAudios} audio`;
        this.hint.style.display = total > 0 ? '' : 'none';
        if (this.clearButton && this.isActive()) {
            this.clearButton.textContent = 'Clear references';
        }
        this.renderOverlay();
        this.tokenMeterController?.scheduleRefresh();
        if (typeof genTabLayout !== 'undefined') {
            genTabLayout.altPromptSizeHandle();
        }
    }

    /** Attaches (once) a click-to-insert-token handler to a reference card. */
    bindCardInsert(container, type) {
        if (container.dataset.minimaxInsertBound) {
            return;
        }
        container.dataset.minimaxInsertBound = 'true';
        container.addEventListener('click', (event) => {
            if (!this.isActive()) {
                return;
            }
            if (event.target.closest('button, video, audio, .alt-prompt-image-container-header')) {
                return;
            }
            let list = this.collectReferences()[type];
            let n = list.indexOf(container) + 1;
            if (n < 1) {
                return;
            }
            this.insertToken(type, n);
        });
        if (!container.title) {
            container.title = 'Click to insert this reference into the prompt. Drag left/right to reorder; tokens renumber by position.';
        }
    }

    /** Inserts a reference token at the current prompt cursor position. */
    insertToken(type, n) {
        let box = this.promptBox;
        let token = this.tokenFor(type, n);
        let start = box.selectionStart ?? box.value.length;
        let end = box.selectionEnd ?? box.value.length;
        let before = box.value.substring(0, start);
        let after = box.value.substring(end);
        let insert = token;
        if (before.length && !/[\s([{"']$/.test(before)) {
            insert = ' ' + insert;
        }
        if (!/^[\s,.)\]}!?;:]/.test(after)) {
            insert = insert + ' ';
        }
        box.value = before + insert + after;
        let position = before.length + insert.length;
        box.focus();
        box.setSelectionRange(position, position);
        box.dispatchEvent(new Event('input'));
    }

    // ==================== Card drag & drop reordering ====================

    /** Attaches (once) drag-to-reorder behavior to a reference card. */
    bindCardDrag(container, type) {
        if (container.dataset.minimaxDragBound) {
            return;
        }
        container.dataset.minimaxDragBound = 'true';
        container.draggable = true;
        container.addEventListener('dragstart', (event) => {
            if (!this.isActive()) {
                return;
            }
            this.dragContext = { container: container, type: type };
            event.dataTransfer.effectAllowed = 'move';
            event.dataTransfer.setData('application/x-minimax-h3-reference', type);
            container.classList.add('minimax-h3-reference-dragging');
        });
        container.addEventListener('dragend', () => {
            this.dragContext = null;
            this.clearDropMarkers();
            container.classList.remove('minimax-h3-reference-dragging');
        });
        for (let media of container.querySelectorAll('img, video, audio')) {
            media.draggable = false;
        }
    }

    /** Containers of the same type as the current drag, in display order. */
    reorderPeers() {
        return this.collectReferences()[this.dragContext.type];
    }

    /** Insertion slot [0..n] among same-type containers for the pointer position. */
    reorderInsertPos(event) {
        let pos = 0;
        for (let container of this.reorderPeers()) {
            let rect = container.getBoundingClientRect();
            if (event.clientY > rect.bottom || (event.clientY >= rect.top && event.clientX > rect.left + rect.width / 2)) {
                pos++;
            }
        }
        return pos;
    }

    updateDropMarker(insertPos) {
        this.clearDropMarkers();
        let peers = this.reorderPeers();
        if (!peers.length) {
            return;
        }
        if (insertPos < peers.length) {
            peers[insertPos].classList.add('minimax-h3-reference-drop-before');
        }
        else {
            peers[peers.length - 1].classList.add('minimax-h3-reference-drop-after');
        }
    }

    clearDropMarkers() {
        for (let elem of this.referenceArea.querySelectorAll('.minimax-h3-reference-drop-before, .minimax-h3-reference-drop-after')) {
            elem.classList.remove('minimax-h3-reference-drop-before', 'minimax-h3-reference-drop-after');
        }
    }

    /** Moves the dragged card so it sits at the given slot among cards of its type. */
    applyReorder(insertPos) {
        let dragged = this.dragContext.container;
        let peers = this.reorderPeers().filter(container => container !== dragged);
        if (insertPos > this.reorderPeers().indexOf(dragged)) {
            insertPos--;
        }
        insertPos = Math.max(0, Math.min(peers.length, insertPos));
        if (insertPos < peers.length) {
            this.referenceArea.insertBefore(dragged, peers[insertPos]);
        }
        else if (peers.length) {
            peers[peers.length - 1].after(dragged);
        }
        // The childList MutationObserver schedules the (coalesced) resync.
    }

    // ==================== Prompt pill overlay ====================

    createOverlay() {
        this.overlay = document.createElement('div');
        this.overlay.id = 'minimax_h3_prompt_highlight';
        this.overlay.className = 'minimax-h3-prompt-highlight';
        this.overlay.setAttribute('aria-hidden', 'true');
        this.overlay.style.display = 'none';
        // The text lives in an inner element that is moved with a transform to
        // mirror the textarea's scroll position. Unlike scrollTop, a transform
        // never clamps, so the overlay can never end up scrolled out of sync
        // while SwarmUI's auto-size logic is mid-flight.
        this.overlayInner = document.createElement('div');
        this.overlayInner.className = 'minimax-h3-prompt-highlight-inner';
        this.overlay.appendChild(this.overlayInner);
        this.promptBox.parentElement.appendChild(this.overlay);
        document.fonts?.ready?.then(() => this.renderOverlay());
        window.addEventListener('resize', () => this.renderOverlay());
    }

    setOverlayActive(active) {
        if (this.overlayActive === active) {
            return;
        }
        this.overlayActive = active;
        this.promptBox.classList.toggle('minimax-h3-highlight-on', active);
        this.promptBox.parentElement.classList.toggle('minimax-h3-overlay-host', active);
        this.overlay.style.display = active ? '' : 'none';
    }

    syncOverlayScroll() {
        if (!this.overlayActive) {
            return;
        }
        this.overlayInner.style.transform = `translate(${-this.promptBox.scrollLeft}px, ${-this.promptBox.scrollTop}px)`;
    }

    /** Mirrors the textarea's exact text metrics and geometry onto the overlay. */
    syncOverlayMetrics() {
        let box = this.promptBox;
        let inner = this.overlayInner;
        let cs = getComputedStyle(box);
        // Every property that can influence glyph metrics or line wrapping must
        // match the textarea exactly, or the overlay's text drifts away from
        // the real (invisible) text and the caret appears misplaced.
        for (let prop of ['fontFamily', 'fontSize', 'fontWeight', 'fontStyle', 'fontVariant', 'fontStretch', 'fontKerning',
            'fontFeatureSettings', 'fontVariantLigatures', 'fontVariantNumeric', 'fontVariantCaps', 'fontVariantEastAsian',
            'fontOpticalSizing', 'fontSizeAdjust', 'letterSpacing', 'wordSpacing', 'lineHeight', 'textTransform',
            'textIndent', 'textRendering', 'tabSize', 'direction', 'textAlign', 'whiteSpace', 'overflowWrap',
            'wordBreak', 'hyphens', 'unicodeBidi', 'writingMode', 'textOrientation']) {
            inner.style[prop] = cs[prop];
        }
        inner.style.paddingTop = cs.paddingTop;
        inner.style.paddingRight = cs.paddingRight;
        inner.style.paddingBottom = cs.paddingBottom;
        inner.style.paddingLeft = cs.paddingLeft;
        let host = box.parentElement;
        let hostRect = host.getBoundingClientRect();
        let rect = box.getBoundingClientRect();
        let borderLeft = parseFloat(cs.borderLeftWidth) || 0;
        let borderRight = parseFloat(cs.borderRightWidth) || 0;
        let borderTop = parseFloat(cs.borderTopWidth) || 0;
        let borderBottom = parseFloat(cs.borderBottomWidth) || 0;
        // clientWidth already excludes any classic scrollbar, and rounds; use
        // it directly so the overlay's wrap width is the textarea's wrap width.
        let contentWidth = box.clientWidth;
        let contentHeight = box.clientHeight;
        this.overlay.style.left = `${rect.left - hostRect.left + borderLeft}px`;
        this.overlay.style.top = `${rect.top - hostRect.top + borderTop}px`;
        this.overlay.style.width = `${contentWidth}px`;
        this.overlay.style.height = `${contentHeight}px`;
        this.overlay.style.borderRadius = cs.borderRadius;
        inner.style.width = `${contentWidth}px`;
    }

    /** Re-renders the colored token pills behind the prompt text. */
    renderOverlay() {
        if (!this.overlay) {
            return;
        }
        let active = this.isActive();
        this.setOverlayActive(active);
        if (!active) {
            return;
        }
        this.syncOverlayMetrics();
        let text = this.promptBox.value;
        let current = this.collectReferences();
        let counts = {
            image: current.image.length,
            video: current.video.length,
            audio: current.audio.length,
        };
        // Fold the extra Unicode forms JavaScript case-insensitive matching does not
        // consistently equate with ASCII. Every replacement is one UTF-16 code unit,
        // so match offsets still address the user's original prompt exactly.
        let matchText = text.replace(/[\u0130\u0131]/g, 'i').replace(/\u017f/g, 's');
        let tokenRegex = /(?<![0-9A-Za-z_@])@[ \t]*(image|img|picture|pic|video|vid|audio|aud|sound)[ \t]*#?[ \t]*(\d{1,2})(?![0-9A-Za-z])|<[ \t]*(image|img|picture|pic|video|vid|audio|aud|sound)[ \t]*#?[ \t]*(\d{1,2})[ \t]*>/gi;
        let html = '';
        let last = 0;
        let match;
        while ((match = tokenRegex.exec(matchText)) !== null) {
            html += minimaxH3EscapeText(text.substring(last, match.index));
            last = match.index + match[0].length;
            let type, n;
            let legacyAudio = false;
            if (match[1] !== undefined) {
                type = MiniMaxH3AliasToType[match[1].toLowerCase()];
                n = parseInt(match[2]);
            }
            else {
                type = MiniMaxH3AliasToType[match[3].toLowerCase()];
                n = parseInt(match[4]);
                legacyAudio = type === 'audio';
            }
            let valid, color = null;
            if (legacyAudio) {
                // Legacy <Audio n> labels index video soundtracks first, then standalone audio.
                if (n >= 1 && n <= counts.video) {
                    valid = true;
                    color = this.colorFor('video', n);
                }
                else if (n > counts.video && n <= counts.video + counts.audio) {
                    valid = true;
                    color = this.colorFor('audio', n - counts.video);
                }
                else {
                    valid = false;
                }
            }
            else {
                valid = n >= 1 && n <= counts[type];
                if (valid) {
                    color = this.colorFor(type, n);
                }
            }
            let cls = valid ? 'minimax-h3-token' : 'minimax-h3-token minimax-h3-token-invalid';
            let style = valid ? ` style="--minimax-ref-color:${color};"` : '';
            html += `<span class="${cls}"${style}>${minimaxH3EscapeText(text.substring(match.index, last))}</span>`;
        }
        html += minimaxH3EscapeText(text.substring(last));
        this.overlayInner.innerHTML = html + String.fromCharCode(0x200b);
        this.syncOverlayScroll();
    }

    // ==================== '@' reference autocomplete ====================

    onPromptInput() {
        this.renderOverlay();
        if (!this.isActive() || document.activeElement !== this.promptBox) {
            this.closeSuggestions();
            return;
        }
        let context = this.getSuggestContext();
        if (!context) {
            this.closeSuggestions();
            return;
        }
        this.openSuggestions(context);
    }

    /** Returns {start, end, partial} when the text before the cursor ends in a partial '@' reference. */
    getSuggestContext() {
        let box = this.promptBox;
        let start = box.selectionStart;
        if (start == null || box.selectionEnd !== start) {
            return null;
        }
        let before = box.value.substring(0, start);
        let match = /(?<![\w@])@([a-zA-Z]{0,7}#?\d{0,2})$/.exec(before);
        if (!match) {
            return null;
        }
        return { start: start - match[0].length, end: start, partial: match[1] };
    }

    closeSuggestions() {
        if (this.suggestPopover) {
            this.suggestPopover.remove();
            this.suggestPopover = null;
        }
    }

    openSuggestions(context) {
        this.closeSuggestions();
        let entries = this.referenceEntries();
        if (!entries.length) {
            return;
        }
        let partial = context.partial.toLowerCase().replace('#', '');
        let matches = partial === '' ? entries
            : entries.filter(entry => entry.keys.some(key => key.startsWith(partial)));
        if (!matches.length) {
            return;
        }
        // The built-in tab-complete popover would overlap ours; ours takes priority for '@'.
        if (typeof promptTabComplete !== 'undefined' && promptTabComplete.popover) {
            promptTabComplete.popover.remove();
            promptTabComplete.popover = null;
        }
        let buttons = [{
            key: 'References',
            key_html: `<span class="minimax-h3-suggest-header">References</span>`,
            className: 'minimax-h3-suggest-header-row',
        }];
        for (let entry of matches) {
            let thumb = entry.thumbSrc
                ? `<img class="minimax-h3-suggest-thumb" src="${entry.thumbSrc}" style="border-color:${entry.color};"/>`
                : `<span class="minimax-h3-suggest-thumb minimax-h3-suggest-thumb-icon" style="border-color:${entry.color};color:${entry.color};">${entry.type === 'video' ? '▶' : '♪'}</span>`;
            buttons.push({
                key: entry.token,
                key_html: `${thumb}<span class="minimax-h3-suggest-token" style="color:${entry.color};">${entry.token}</span><span class="minimax-h3-suggest-name">${escapeHtml(entry.filename || '')}</span>`,
                className: 'minimax-h3-suggest-item',
                action: () => this.applyCompletion(context, entry),
            });
        }
        let rect = this.promptBox.getBoundingClientRect();
        this.suggestPopover = new AdvancedPopover('minimax_ref_suggest', buttons, false,
            rect.x, rect.y + this.promptBox.offsetHeight + 6, this.promptBox.parentElement,
            matches[0].token, this.promptBox.offsetHeight + 6, 400);
        // The popover estimates row heights at 1.3rem; our thumbnail rows are taller, so correct it.
        let remPixels = parseFloat(getComputedStyle(document.documentElement).fontSize);
        this.suggestPopover.blockHeight = remPixels * 1.9;
        this.suggestPopover.expectedHeight = buttons.length * this.suggestPopover.blockHeight;
        this.suggestPopover.reposition();
    }

    applyCompletion(context, entry) {
        let box = this.promptBox;
        let before = box.value.substring(0, context.start);
        let after = box.value.substring(context.end);
        let insert = entry.token + (/^[\s,.)\]}!?;:]/.test(after) ? '' : ' ');
        box.value = before + insert + after;
        let position = before.length + insert.length;
        box.focus();
        box.setSelectionRange(position, position);
        box.dispatchEvent(new Event('input'));
    }

    onSuggestKeydown(event) {
        if (this.suggestPopover && !this.suggestPopover.popover) {
            this.suggestPopover = null;
        }
        if (!this.suggestPopover || event.target !== this.promptBox) {
            return;
        }
        if (event.shiftKey || event.ctrlKey || event.altKey || event.metaKey) {
            return;
        }
        if (!['Escape', 'Tab', 'Enter', 'ArrowUp', 'ArrowDown'].includes(event.key)) {
            return;
        }
        this.suggestPopover.onKeyDown(event);
        if (['Escape', 'Tab', 'Enter'].includes(event.key)) {
            this.closeSuggestions();
        }
        event.preventDefault();
        event.stopImmediatePropagation();
    }

    syncSlots(references, inputIds) {
        inputIds.forEach((id, index) => {
            let input = document.getElementById(id);
            if (!input) {
                return;
            }
            let reference = references[index];
            if (reference) {
                let media = reference.querySelector('.alt-prompt-image, .minimax-h3-prompt-reference-preview');
                let filedata = reference.dataset.filedata || media?.dataset.filedata;
                // The file payloads are multi-megabyte base64 strings; only touch
                // the attribute when the slot actually changes.
                if (input.dataset.filedata !== filedata) {
                    input.dataset.filedata = filedata;
                }
                let displayFilename = reference.dataset.filename || media?.dataset.filename || '';
                let storageFilename = reference.dataset.storageFilename || displayFilename;
                if (input.dataset.filename !== storageFilename) {
                    input.dataset.filename = storageFilename;
                }
                input.dataset.has_data = 'true';
            }
            else if (input.dataset.has_data) {
                delete input.dataset.filedata;
                delete input.dataset.filename;
                delete input.dataset.duration;
                delete input.dataset.resolution;
                delete input.dataset.has_data;
                input.value = '';
            }
            let parent = findParentOfClass(input, 'auto-input');
            let label = parent?.querySelector('.auto-file-input-filename');
            let referenceMedia = reference?.querySelector('.alt-prompt-image, .minimax-h3-prompt-reference-preview');
            let referenceFilename = reference?.dataset.filename || referenceMedia?.dataset.filename || '';
            if (label && label.textContent !== referenceFilename) {
                label.textContent = referenceFilename;
            }
        });
    }

    // ==================== Single-reference trim popup ====================

    /** Mirrors card trim windows into the internal 'Reference Video Trims' text param,
     * as comma-separated '<slot>:<start>-<end>' seconds in current display order. */
    syncVideoTrims(videos) {
        let input = document.getElementById(this.trimsInputId);
        if (!input) {
            return;
        }
        let parts = [];
        videos.forEach((container, index) => {
            if (container.dataset.trimStart && container.dataset.trimEnd) {
                parts.push(`${index + 1}:${container.dataset.trimStart}-${container.dataset.trimEnd}`);
            }
        });
        let value = parts.join(',');
        if (input.value !== value) {
            input.value = value;
            triggerChangeFor(input);
        }
    }

    /** Opens the single-file trim popup (the shared SECoursesTrimPopup) for one video or audio reference. */
    openTrimPopup(file) {
        let type = this.mediaType(file);
        if (type !== 'video' && type !== 'audio') {
            showError('Trim works on video or audio references. Add images with the Add References button.');
            return;
        }
        let limit = type === 'video' ? this.maxVideos : this.maxAudios;
        if (this.count(type) >= limit) {
            showError(`MiniMax H3 supports at most ${limit} ${type} references. Remove one first.`);
            return;
        }
        this.closeTrimPopup();
        this.trimPopup = new SECoursesTrimPopup(file, {
            type: type,
            title: '✂ Trim Reference',
            addLabel: '➕ Add Reference',
            addTitle: 'Add this file as a reference. Only the selected window is used at generation time.',
            onAdd: (popup) => this.confirmTrimAdd(popup),
            onClose: (popup) => {
                if (this.trimPopup === popup) {
                    this.trimPopup = null;
                }
            },
        });
    }

    closeTrimPopup() {
        let popup = this.trimPopup;
        if (!popup) {
            return;
        }
        this.trimPopup = null;
        popup.close();
    }

    /** Adds the popup's file as a reference: audio is sliced to a WAV right here in the
     * browser, video keeps its full data and carries the window to the backend's exact
     * Video Slice trim (so there is no client-side re-encode of video). */
    async confirmTrimAdd(popup) {
        if (!popup || popup.busy) {
            return;
        }
        popup.setBusy(true);
        try {
            if (!popup.trimmed()) {
                await this.addFiles([popup.file]);
            }
            else if (popup.type === 'audio') {
                popup.setNote('Rendering trimmed audio…');
                let base = popup.file.name.replace(/\.[^.]+$/, '');
                let wav = await SECoursesTrimPopup.sliceAudioToWav(popup.file, popup.start, popup.end,
                    `${base} [${popup.start.toFixed(2)}s-${popup.end.toFixed(2)}s].wav`);
                await this.addFiles([wav]);
            }
            else {
                this.ensureEnabled();
                let data = await this.readFile(popup.file);
                let container = this.addMedia(data, popup.file.name, 'video', URL.createObjectURL(popup.file),
                    minimaxH3StorageFilename(popup.file.name));
                this.setReferenceTrimWindow(container, popup.start, popup.end);
                this.syncAll();
            }
            this.closeTrimPopup();
        }
        catch (error) {
            popup.setBusy(false);
            popup.setNote(`Failed: ${error?.message || error}`);
        }
    }

    /** Records (or clears, with nulls) the backend trim window of a video reference card and its badge. */
    setReferenceTrimWindow(container, start, end) {
        let badge = container.querySelector('.minimax-h3-prompt-reference-trim-badge');
        if (start === null || end === null) {
            delete container.dataset.trimStart;
            delete container.dataset.trimEnd;
            badge?.remove();
            return;
        }
        container.dataset.trimStart = `${Math.round(start * 1000) / 1000}`;
        container.dataset.trimEnd = `${Math.round(end * 1000) / 1000}`;
        if (!badge) {
            badge = document.createElement('span');
            badge.className = 'minimax-h3-prompt-reference-trim-badge';
            badge.title = 'Only this window of the video is used at generation time. Click ✂ Trim to change it.';
            container.insertBefore(badge, container.querySelector('.minimax-h3-prompt-reference-name'));
        }
        badge.textContent = `✂ ${start.toFixed(2)}s – ${end.toFixed(2)}s`;
    }

    /** Opens the trim popup for an existing video or audio reference card. A video keeps its full data and only the
     * backend window changes (the popup preselects the current one); audio is sliced again in the browser. */
    openReferenceTrim(container) {
        let type = container.dataset.referenceType;
        if (type !== 'video' && type !== 'audio') {
            return;
        }
        let media = container.querySelector('.minimax-h3-prompt-reference-preview');
        let source = { name: container.dataset.filename || `${type} reference`, url: media?.currentSrc || media?.src || container.dataset.filedata };
        this.closeTrimPopup();
        this.trimPopup = new SECoursesTrimPopup(source, {
            type: type,
            title: type === 'video' ? '✂ Trim Video Reference' : '✂ Trim Audio Reference',
            addLabel: '✂ Apply Trim',
            addTitle: type === 'video'
                ? 'Use only the selected window of this video at generation time (select the full range to clear the trim).'
                : 'Replace this audio reference with the selected window.',
            start: type === 'video' && container.dataset.trimStart ? Number(container.dataset.trimStart) : undefined,
            end: type === 'video' && container.dataset.trimEnd ? Number(container.dataset.trimEnd) : undefined,
            onAdd: (popup) => this.confirmReferenceTrim(popup, container),
            onClose: (popup) => {
                if (this.trimPopup === popup) {
                    this.trimPopup = null;
                }
            },
        });
    }

    async confirmReferenceTrim(popup, container) {
        if (!popup || popup.busy) {
            return;
        }
        popup.setBusy(true);
        try {
            if (!container.isConnected) {
                throw new Error('this reference was removed');
            }
            if (popup.type === 'video') {
                if (popup.trimmed()) {
                    this.setReferenceTrimWindow(container, popup.start, popup.end);
                }
                else {
                    this.setReferenceTrimWindow(container, null, null);
                }
            }
            else if (popup.trimmed()) {
                popup.setNote('Rendering trimmed audio…');
                let base = (container.dataset.filename || 'audio').replace(/\.[^.]+$/, '').replace(/ \[[0-9.]+s-[0-9.]+s\]$/, '');
                let wav = await SECoursesTrimPopup.sliceAudioToWav({ url: popup.sourceUrl }, popup.start, popup.end,
                    `${base} [${popup.start.toFixed(2)}s-${popup.end.toFixed(2)}s].wav`);
                let data = await this.readFile(wav);
                let media = container.querySelector('.minimax-h3-prompt-reference-preview');
                if (media) {
                    let previous = media.src;
                    media.src = URL.createObjectURL(wav);
                    if (previous && previous.startsWith('blob:')) {
                        URL.revokeObjectURL(previous);
                    }
                }
                container.dataset.filedata = data;
                container.dataset.filename = wav.name;
                container.dataset.storageFilename = minimaxH3StorageFilename(wav.name);
                let name = container.querySelector('.minimax-h3-prompt-reference-name');
                if (name) {
                    name.textContent = wav.name;
                    name.title = wav.name;
                }
            }
            this.syncAll();
            this.closeTrimPopup();
        }
        catch (error) {
            popup.setBusy(false);
            popup.setNote(`Failed: ${error?.message || error}`);
        }
    }
}

let minimaxH3PromptReferences = new MiniMaxH3PromptReferences();
sessionReadyCallbacks.push(() => minimaxH3PromptReferences.register());

/** MiniMax H3 core parameters backed by an optional ComfyUI node: the backend advertises the
 * feature when the node is installed, and these changers keep the matching parameter visible
 * only while a MiniMax H3 architecture model is actually selected. */
let minimaxH3NodeFeatureSeen = {};
function minimaxH3NodeGatedFeature(flag) {
    let present = currentBackendFeatureSet.includes(flag);
    if (!(flag in minimaxH3NodeFeatureSeen)) {
        minimaxH3NodeFeatureSeen[flag] = present;
    }
    else if (!minimaxH3NodeFeatureSeen[flag] && present) {
        minimaxH3NodeFeatureSeen[flag] = true;
    }
    if (!minimaxH3NodeFeatureSeen[flag]) {
        return [[], []];
    }
    let compat = typeof currentModelHelper != 'undefined' ? currentModelHelper.curCompatClass : null;
    if (compat === 'minimax-h3') {
        return [[flag], []];
    }
    return [[], [flag]];
}
/** True when the Image To Video group is enabled with a MiniMax H3 architecture video model (Init Image + Video Model flow). */
function minimaxH3VideoModelSelected() {
    try {
        let select = document.getElementById('input_videomodel');
        let toggle = document.getElementById('input_group_content_imagetovideo_toggle');
        if (!select || !select.value || (toggle && !toggle.checked)) {
            return false;
        }
        let data = typeof modelsHelpers != 'undefined' ? modelsHelpers.getDataFor('Stable-Diffusion', select.value) : null;
        let compat = data?.compat_class ?? data?.modelClass?.compatClass?.id ?? '';
        return `${compat}` === 'minimax-h3';
    }
    catch (e) {
        return false;
    }
}

/** Init Audio: like the node-gated features above, but the group also applies to the Image To Video flow, so it stays
 * visible while a MiniMax H3 video model is selected there even when the base model is an image model. */
function minimaxH3InitAudioFeature() {
    let flag = 'minimax_h3_init_audio';
    let [add, remove] = minimaxH3NodeGatedFeature(flag);
    if (remove.includes(flag) && minimaxH3VideoModelSelected()) {
        return [[flag], []];
    }
    return [add, remove];
}

/** Sampling shifts apply to a MiniMax H3 base model or to the optional MiniMax H3 Image To Video model. */
function minimaxH3SamplingShiftFeature() {
    let flag = 'minimax_h3_sampling_shifts';
    let [add, remove] = minimaxH3NodeGatedFeature(flag);
    if (remove.includes(flag) && minimaxH3VideoModelSelected()) {
        return [[flag], []];
    }
    return [add, remove];
}

/** Long Lip Sync belongs to the Init Audio flow, so it follows the same MiniMax H3 base or Image To Video model gating.
 * Gated only by its backend node, the checkbox stayed on after a Long Lip Sync preset and was sent with other models. */
function minimaxH3LongLipSyncFeature() {
    let flag = 'secourses_h3_long_lip_sync';
    let [add, remove] = minimaxH3NodeGatedFeature(flag);
    if (remove.includes(flag) && minimaxH3VideoModelSelected()) {
        return [[flag], []];
    }
    return [add, remove];
}

/** The mouth pass finishes MiniMax H3 base or Image To Video frames, so it follows the same model gating as Long Lip Sync. */
function minimaxH3MouthPassFeature() {
    let flag = 'secourses_h3_mouth_pass';
    let [add, remove] = minimaxH3NodeGatedFeature(flag);
    if (remove.includes(flag) && minimaxH3VideoModelSelected()) {
        return [[flag], []];
    }
    return [add, remove];
}

/** The MiniMax H3 Director options (upscale, fast motion fix, finishing) work on MiniMax H3 base or Image To Video videos,
 * so they follow the same model gating as the mouth pass. */
function minimaxH3VideoPassFeature(flag) {
    let [add, remove] = minimaxH3NodeGatedFeature(flag);
    if (remove.includes(flag) && minimaxH3VideoModelSelected()) {
        return [[flag], []];
    }
    return [add, remove];
}

/** The Tela engine switch renders MiniMax H3 base models, MiniMax H3 Image models and the MiniMax H3 Image To Video model. */
function minimaxH3TelaFeature() {
    let flag = 'secourses_h3_tela';
    let [add, remove] = minimaxH3NodeGatedFeature(flag);
    if (remove.includes(flag)) {
        let compat = typeof currentModelHelper != 'undefined' ? currentModelHelper.curCompatClass : null;
        if (compat === 'minimax-h3-image' || minimaxH3VideoModelSelected()) {
            return [[flag], []];
        }
    }
    return [add, remove];
}

if (typeof featureSetChangers != 'undefined') {
    featureSetChangers.push(() => minimaxH3TelaFeature());
    featureSetChangers.push(() => minimaxH3NodeGatedFeature('minimax_h3_speed'));
    featureSetChangers.push(() => minimaxH3NodeGatedFeature('minimax_h3_low_vram'));
    featureSetChangers.push(() => minimaxH3NodeGatedFeature('minimax_h3_face_inpaint'));
    featureSetChangers.push(() => minimaxH3InitAudioFeature());
    featureSetChangers.push(() => minimaxH3SamplingShiftFeature());
    featureSetChangers.push(() => minimaxH3LongLipSyncFeature());
    featureSetChangers.push(() => minimaxH3MouthPassFeature());
    featureSetChangers.push(() => minimaxH3NodeGatedFeature('minimax_h3_genjutsu'));
    featureSetChangers.push(() => minimaxH3VideoPassFeature('minimax_h3_director_upscale'));
    featureSetChangers.push(() => minimaxH3VideoPassFeature('minimax_h3_fast_motion'));
    featureSetChangers.push(() => minimaxH3VideoPassFeature('secourses_h3_director_finish'));
    // re-evaluate when the Image To Video model or group toggle changes (the core only re-evaluates on base model
    // changes); delegated so it also works when the parameter inputs are (re)built after this script loads
    document.addEventListener('change', (event) => {
        let id = event.target?.id;
        if ((id == 'input_videomodel' || id == 'input_group_content_imagetovideo_toggle') && typeof reviseBackendFeatureSet == 'function') {
            reviseBackendFeatureSet();
        }
    }, true);
}
// ==================== MiniMax H3 Dialogue helper ====================

// BEGIN SECoursesMiniMaxH3Dialogue builder (pure text, no DOM: tests/dialogue_parity runs this block under node.js)
/**
 * Port of FoleyExtension's director_dialogue.py build_dialogue_prompt (the ComfyUI "Dialogue Line Builder - MiniMax
 * H3" node, SECoursesH3DialoguePrompt): the same fields, choices and wording, so the prompt the Dialogue helper writes
 * into the prompt box is the prompt that node produces for the same inputs. Change both together.
 * Python details kept: whitespace and letters follow Python's str rules, round() is half to even and % is never
 * negative.
 */
(function (root) {
    "use strict";

    const FPS = 24;
    const LANGUAGES = ["English", "Arabic", "Chinese", "French", "German", "Italian", "Japanese", "Korean", "Portuguese", "Russian", "Spanish"];
    const VOICE_AI = "AI voice from the description";
    const VOICE_SOURCES = ["@audio1 voice reference", "@audio2 voice reference", VOICE_AI];
    const LOOK_TEXT = "look from the description";
    const LOOK_SOURCES = [LOOK_TEXT, "@image1 look reference", "@image2 look reference", "@image3 look reference", "@image4 look reference"];
    const ON_CAMERA = "on camera (lips move)";
    const VOICE_OVER = "off-screen voice-over";
    const SPEAKER_MODES = [ON_CAMERA, VOICE_OVER];
    const CAMERA_MEDIUM = "steady medium shot";
    const CAMERA_CLOSE = "steady close-up";
    const CAMERA_PUSH = "slow push-in";
    const CAMERA_SCENE = "as written in the scene field";
    const CAMERAS = [CAMERA_MEDIUM, CAMERA_CLOSE, CAMERA_PUSH, CAMERA_SCENE];
    const FORMAT_AUTO = "auto";
    const FORMAT_REFERENCES = "references (six sections)";
    const FORMAT_TEXT = "text only (three fields)";
    const PROMPT_FORMATS = [FORMAT_AUTO, FORMAT_REFERENCES, FORMAT_TEXT];
    const DEFAULT_LINE = "Good morning. Let me show you something *new* today.";
    const DEFAULT_DELIVERY = "calm, warm and clear";

    // Planning heuristics only: natural English speech runs about 2-3 words per second.
    const WORDS_PER_SECOND = 2.5;
    const CHARACTERS_PER_SECOND = { Chinese: 4.5, Japanese: 6.5, Korean: 5.5 };
    const LEAD_IN_SECONDS = 0.5;
    const TURN_PAUSE_SECONDS = 0.6;
    const SETTLE_SECONDS = 1.0;
    const MIN_SUGGESTED_SECONDS = 5.0;
    const QUALITY_TESTED_SECONDS = 15.0;

    // Python's whitespace (re's \s and str.strip()): U+0009-000D, 001C-0020, 0085, 00A0, 1680, 2000-200A, 2028, 2029,
    // 202F, 205F and 3000.
    const SPACE_CLASS = "\\t\\n\\v\\f\\r\\x1c-\\x20\\x85\\xa0\\u1680\\u2000-\\u200a\\u2028\\u2029\\u202f\\u205f\\u3000";
    const WHITESPACE = new RegExp(`[${SPACE_CLASS}]+`, "gu");
    const EDGE_SPACE = new RegExp(`^[${SPACE_CLASS}]+|[${SPACE_CLASS}]+$`, "gu");
    const EMPTY_MARKERS = new Set(["", "n/a", "na", "none", "-", "--"]);
    const EMPHASIS = /\*([^*\n]+?)\*/gu;
    const DIALOGUE_TAG = new RegExp(`</?[${SPACE_CLASS}]*d[${SPACE_CLASS}]*>`, "iu");
    const TERMINAL = [".", "!", "?", "…", '"', "'", ")", "。", "！", "？"];
    // Python's [^\W_]: a letter or number (str.isalnum), never the underscore.
    const WORD = /[\p{L}\p{N}]+(?:['’][\p{L}\p{N}]+)*/gu;
    const LETTER = /[\p{L}\p{N}]/gu;
    const OPTION_TOKEN = /^@(audio|image)(\d+)\b/u;
    const LOWERCASE = /^\p{Lowercase}$/u;
    // reference_gallery_nodes.py TOKEN_MATCHER / NATIVE_TOKEN_MATCHER (@image1, @audio 2, <Picture 1>, ...).
    const TOKEN_MATCHER = /(?<![0-9A-Za-z_@])@[ \t]*(image|img|picture|pic|video|vid|audio|aud|sound)[ \t]*#?[ \t]*(\p{Nd}{1,2})(?![0-9A-Za-z])/iu;
    const NATIVE_TOKEN_MATCHER = /<[ \t]*(image|img|picture|pic|video|vid|audio|aud|sound)[ \t]*#?[ \t]*(\p{Nd}{1,2})[ \t]*>/iu;

    /** Python round(): half to even. */
    function pyRound(value) {
        let floor = Math.floor(value);
        let diff = value - floor;
        if (diff > 0.5) return floor + 1;
        if (diff < 0.5) return floor;
        return floor % 2 === 0 ? floor : floor + 1;
    }

    /** Python's f"{value:g}" (6 significant digits, no trailing zeros, two-digit exponent). */
    function formatG(value) {
        let text = Number(value).toPrecision(6);
        let exponent = '';
        if (text.includes('e')) {
            [text, exponent] = text.split('e');
            exponent = `e${exponent[0]}${exponent.slice(1).padStart(2, '0')}`;
        }
        if (text.includes('.')) {
            text = text.replace(/0+$/, '').replace(/\.$/, '');
        }
        return text + exponent;
    }

    function pyStr(text) {
        return text ? String(text) : '';
    }

    function strip(text) {
        return text.replace(EDGE_SPACE, '');
    }

    function firstCharacter(text) {
        return String.fromCodePoint(text.codePointAt(0));
    }

    function capitalize(text) {
        if (!text) {
            return text;
        }
        let first = firstCharacter(text);
        return LOWERCASE.test(first) ? first.toUpperCase() + text.slice(first.length) : text;
    }

    /** One line of text: whitespace runs (newlines included) become single spaces. */
    function collapse(text) {
        return strip(pyStr(text).replace(WHITESPACE, ' '));
    }

    /** Like collapse but placeholders such as 'N/A' or 'none' count as empty. */
    function clean(text) {
        text = collapse(text);
        return EMPTY_MARKERS.has(text.toLowerCase()) ? '' : text;
    }

    /** A field embedded mid-sentence: no trailing full stop, comma or semicolon. */
    function clause(text) {
        return clean(text).replace(/[ .,;:]+$/u, '');
    }

    /** A field used as its own sentence: capital first letter and a closing mark. */
    function sentence(text) {
        text = capitalize(clean(text));
        if (!text) {
            return '';
        }
        if (!TERMINAL.some(mark => text.endsWith(mark))) {
            text += '.';
        }
        return text;
    }

    function quotedList(words) {
        let quoted = words.map(word => `"${word}"`);
        if (quoted.length <= 2) {
            return quoted.join(' and ');
        }
        return quoted.slice(0, -1).join(', ') + ' and ' + quoted[quoted.length - 1];
    }

    /** Words the user wrapped in *asterisks*, in order and without duplicates. */
    function emphasizedWords(line) {
        let words = [];
        for (let match of pyStr(line).matchAll(EMPHASIS)) {
            let word = strip(match[1]);
            if (word && !words.includes(word)) {
                words.push(word);
            }
        }
        return words;
    }

    /** Rough speaking time of one line (planning heuristic, not a measurement). */
    function estimateSpeechSeconds(line, language = 'English') {
        let plain = pyStr(line).replaceAll('*', '');
        if (language in CHARACTERS_PER_SECOND) {
            return (plain.match(LETTER) || []).length / CHARACTERS_PER_SECOND[language];
        }
        return (plain.match(WORD) || []).length / WORDS_PER_SECOND;
    }

    /** MiniMax H3 frame count at 24 fps, rounded up onto the 17k+5 grid (5, 22, 39, ... 124, ...). */
    function h3FramesForSeconds(seconds) {
        let frames = Math.max(5, pyRound(Number(seconds) * FPS));
        return frames + (((5 - frames % 17) % 17) + 17) % 17;
    }

    function optionToken(value, options, field, kind) {
        if (!options.includes(value)) {
            throw new Error(`Unknown ${field} '${value}'. Choose one of: ${options.join(', ')}.`);
        }
        let match = OPTION_TOKEN.exec(value);
        if (match && match[1] === kind) {
            return `@${kind}${parseInt(match[2], 10)}`;
        }
        return null;
    }

    function citesGalleryFile(text) {
        return TOKEN_MATCHER.test(text || '') || NATIVE_TOKEN_MATCHER.test(text || '');
    }

    function makeSpeaker(index, line, delivery, character, voiceSource, lookSource, speakerMode) {
        let suffix = index === 1 ? '' : `_${index}`;
        line = collapse(line);
        if (DIALOGUE_TAG.test(line)) {
            throw new Error(`line${suffix} contains a <d> tag. Type only the spoken words; the builder adds <d>[Language] ...</d> itself.`);
        }
        if (!SPEAKER_MODES.includes(speakerMode)) {
            throw new Error(`Unknown speaker_mode${suffix} '${speakerMode}'. Choose one of: ${SPEAKER_MODES.join(', ')}.`);
        }
        return {
            index: index,
            id: `(S${index})`,
            line: line,
            delivery: clause(delivery),
            character: clause(character),
            voice: optionToken(voiceSource, VOICE_SOURCES, `voice_source${suffix}`, 'audio'),
            look: optionToken(lookSource, LOOK_SOURCES, `look_source${suffix}`, 'image'),
            voiceOver: speakerMode === VOICE_OVER,
        };
    }

    function cameraSentence(camera, onCameraCount) {
        if (camera === CAMERA_SCENE) {
            return '';
        }
        if (camera === CAMERA_CLOSE) {
            return [
                'The camera holds a steady close-up.',
                'The camera holds a steady close-up with the speaking face and mouth clearly visible.',
                'The camera holds a steady close two-shot with both faces and mouths clearly visible.',
            ][onCameraCount];
        }
        if (camera === CAMERA_PUSH) {
            return [
                'The camera pushes in slowly with small amplitude.',
                'The camera pushes in slowly with small amplitude toward the speaking face.',
                'The camera pushes in slowly with small amplitude on the two speakers, both faces clearly visible.',
            ][onCameraCount];
        }
        return [
            'The camera holds a steady medium shot at eye level.',
            'The camera holds a steady medium shot at eye level with the speaking face clearly visible.',
            'The camera holds a steady medium two-shot at eye level with both faces clearly visible.',
        ][onCameraCount];
    }

    function speechSentence(speaker, language, position) {
        let descriptors = [speaker.character, position].filter(text => text);
        let who = `${speaker.label || speaker.role} ${speaker.id}`;
        if (descriptors.length) {
            who += ', ' + descriptors.join(', ') + ',';
        }
        let verb = speaker.voiceOver ? 'says in an off-screen voiceover' : (speaker.index === 1 ? 'says' : 'answers');
        let voice = speaker.voice ? `, with the voice timbre of ${speaker.voice}` : '';
        let opening = speaker.index > 1 ? 'After a short pause, ' + who : capitalize(who);
        let text = `${opening} ${verb}${voice}: <d>[${language}] ${speaker.line}</d>`;
        if (speaker.voiceOver && speaker.label) {
            text += ` while ${speaker.label}'s lips remain completely closed.`;
        }
        let stress = emphasizedWords(speaker.line);
        if (speaker.delivery) {
            text += ` The line is spoken with this delivery: ${speaker.delivery}`;
            text += stress.length ? `, with extra stress on ${quotedList(stress)}.` : '.';
        }
        else if (stress.length) {
            text += ` Extra stress falls on ${quotedList(stress)}.`;
        }
        return text;
    }

    const DEFAULTS = {
        line: DEFAULT_LINE, delivery: DEFAULT_DELIVERY, character: '', scene: '', sound_effects: '', language: 'English',
        voice_source: VOICE_AI, look_source: LOOK_TEXT, speaker_mode: ON_CAMERA, line_2: '', delivery_2: '', character_2: '',
        voice_source_2: VOICE_AI, look_source_2: LOOK_TEXT, speaker_mode_2: ON_CAMERA, camera: CAMERA_MEDIUM,
        prompt_format: FORMAT_AUTO, extra_prompt: '',
    };

    /** Same arguments (snake_case) as the Python build_dialogue_prompt; returns { prompt, preview, suggestedSeconds }. */
    function buildDialoguePrompt(options = {}) {
        let o = { ...DEFAULTS };
        for (let [key, value] of Object.entries(options)) {
            if (value !== undefined) {
                o[key] = value;
            }
        }
        if (!LANGUAGES.includes(o.language)) {
            throw new Error(`Unknown language '${o.language}'. Choose one of: ${LANGUAGES.join(', ')}.`);
        }
        if (!CAMERAS.includes(o.camera)) {
            throw new Error(`Unknown camera '${o.camera}'. Choose one of: ${CAMERAS.join(', ')}.`);
        }
        if (!PROMPT_FORMATS.includes(o.prompt_format)) {
            throw new Error(`Unknown prompt_format '${o.prompt_format}'. Choose one of: ${PROMPT_FORMATS.join(', ')}.`);
        }

        let speakers = [makeSpeaker(1, o.line, o.delivery, o.character, o.voice_source, o.look_source, o.speaker_mode)];
        if (!speakers[0].line) {
            throw new Error('The line is empty. Type the words the speaker says.');
        }
        if (collapse(o.line_2)) {
            speakers.push(makeSpeaker(2, o.line_2, o.delivery_2, o.character_2, o.voice_source_2, o.look_source_2, o.speaker_mode_2));
        }
        for (let [kind, field] of [['voice', 'voice_source'], ['look', 'look_source']]) {
            if (speakers.length === 2 && speakers[0][kind] && speakers[0][kind] === speakers[1][kind]) {
                throw new Error(`Both speakers use ${speakers[0][kind]} in ${field} and ${field}_2. Give each speaker a different reference, or let one of them use the description.`);
            }
        }

        let extra = strip(pyStr(o.extra_prompt));
        let warnings = [];
        let cited = speakers.some(s => s.voice || s.look);
        let references;
        if (o.prompt_format === FORMAT_TEXT) {
            references = false;
            if (cited) {
                warnings.push('Text-only format: the voice and look references are left out; the speakers come from the descriptions alone.');
                for (let speaker of speakers) {
                    speaker.voice = null;
                    speaker.look = null;
                }
            }
        }
        else {
            references = o.prompt_format === FORMAT_REFERENCES || cited || citesGalleryFile(extra);
        }

        let two = speakers.length === 2;
        let subject = 0;
        for (let speaker of speakers) {
            speaker.role = two ? (speaker.index === 1 ? 'the first speaker' : 'the second speaker') : 'the speaker';
            speaker.label = null;
            if (references && speaker.look) {
                subject += 1;
                speaker.label = `<Subject ${subject}>`;
            }
        }
        let onCamera = speakers.filter(s => !s.voiceOver);
        let positions = two && onCamera.length === 2 && o.camera !== CAMERA_SCENE;

        let sfx = sentence(o.sound_effects);
        let style;
        if (onCamera.length === 0) {
            style = !two
                ? 'A voice-over scene with clean, close studio audio focused on the narrated line.'
                : 'A voice-over scene with clean, close studio audio; the two voices stay clearly distinct and the lines alternate without overlap.';
        }
        else if (two) {
            style = 'A two-person dialogue scene with clean, natural production audio; each speaker keeps a clearly distinct voice and the lines alternate without overlap.';
        }
        else {
            style = 'A dialogue scene with clean, natural production audio focused on the spoken line.';
        }

        let body = [];
        let sceneSentence = sentence(o.scene);
        if (sceneSentence) {
            body.push(sceneSentence);
        }
        let camera = cameraSentence(o.camera, onCamera.length);
        if (camera) {
            body.push(camera);
        }
        for (let speaker of speakers) {
            let position = '';
            if (positions) {
                position = speaker.index === 1 ? 'on the left of the frame' : 'on the right of the frame';
            }
            body.push(speechSentence(speaker, o.language, position));
        }
        let bed = sfx ? 'only the ambience continues' : 'only quiet room tone continues';
        if (!onCamera.length) {
            body.push(`After the last word the voice-over ends and ${bed} to the end of the clip.`);
        }
        else if (onCamera.length === 2) {
            body.push(`After the last word the lips close, the jaws settle and both faces hold their final expressions; ${bed} to the end of the clip.`);
        }
        else {
            body.push(`After the last word the lips close, the jaw settles and the face holds its final expression; ${bed} to the end of the clip.`);
        }
        // Ref2VA puts the style sentence before [Shot 1]; the text-only layout opens [Shot 1] with it.
        let description = references ? `${style}\n\n[Shot 1] ` + body.join(' ') : `[Shot 1] ${style} ` + body.join(' ');
        if (extra) {
            description += '\n' + extra;
        }

        let voices = two ? 'voices' : 'voice';
        let soundscape = sfx || (onCamera.length ? 'Quiet, natural room tone.' : 'Quiet, clean studio room tone.');
        soundscape += ` Clean production audio keeps the ${voices} clear and close, in front of the mix.`;

        let prompt;
        if (references) {
            let definitions = [], retention = [];
            for (let speaker of speakers) {
                if (speaker.label) {
                    let lead = speaker.character ? `${speaker.label} is ${speaker.character}, whose` : `${speaker.label} is the person whose`;
                    definitions.push(`${lead} facial identity, hair and clothing come from ${speaker.look}.`);
                    retention.push(`${speaker.label} (appears in [Shot 1]): fully_preserved - the facial identity, hair and clothing from ${speaker.look} stay consistent while the expression and mouth follow the performance.`);
                }
            }
            for (let speaker of speakers) {
                if (!speaker.voice) {
                    continue;
                }
                let target = `${speaker.label || speaker.role} ${speaker.id}`;
                if (!speaker.label && speaker.character) {
                    target += `, ${speaker.character}`;
                }
                let owner = `${speaker.label || speaker.role}'s`;
                if (speaker.delivery) {
                    definitions.push(`${speaker.voice} is the voice-timbre reference for ${target}; its original signal and words are not copied, and the delivery follows the written direction.`);
                    retention.push(`${speaker.voice}: reference - its vocal timbre guides ${owner} newly generated speech with a new delivery, without copying the source signal or words.`);
                }
                else {
                    definitions.push(`${speaker.voice} is the voice-timbre and delivery reference for ${target}; its original signal and words are not copied.`);
                    retention.push(`${speaker.voice}: reference - its vocal timbre and delivery guide ${owner} newly generated speech without copying the source signal or words.`);
                }
            }
            let tasks = [];
            if (speakers.some(s => s.label)) {
                tasks.push('reference generation');
            }
            if (speakers.some(s => s.voice)) {
                tasks.push('audio reference');
            }
            if (!tasks.length) {
                tasks.push('reference generation');
            }
            let summary;
            if (two) {
                summary = 'A two-person dialogue scene in which two speakers exchange one line each, every voice stable and clearly distinct.';
            }
            else if (onCamera.length) {
                summary = 'A dialogue scene in which one speaker says a single line with clear, natural delivery.';
            }
            else {
                summary = 'A scene carried by one off-screen voice-over line with clear, natural delivery.';
            }
            prompt = [
                'subject_definitions:',
                definitions.join('\n') || 'N/A',
                '',
                'summary:',
                `[${tasks.join(' + ')}] ${summary}`,
                '',
                'retention_analysis:',
                retention.join('\n') || 'N/A',
                '',
                'detailed_description:',
                description,
                '',
                'overall_soundscape:',
                soundscape,
                '',
                'non_diegetic_music:',
                'N/A',
            ].join('\n');
        }
        else {
            prompt = [
                `integrated_multimodal_description: ${description}`,
                '',
                `overall_soundscape: ${soundscape}`,
                '',
                'non_diegetic_music: N/A',
            ].join('\n');
        }

        let speech = speakers.map(s => estimateSpeechSeconds(s.line, o.language));
        let planned = LEAD_IN_SECONDS + speech.reduce((a, b) => a + b, 0) + TURN_PAUSE_SECONDS * (speakers.length - 1) + SETTLE_SECONDS;
        let suggested = Math.max(MIN_SUGGESTED_SECONDS, Math.ceil(planned * 2.0) / 2.0);
        if (suggested > QUALITY_TESTED_SECONDS) {
            warnings.push(`About ${formatG(suggested)} s is longer than the quality-tested 15 s: generate the lines as separate takes and join them with the Dialogue Track Builder.`);
        }

        let preview = [
            'Format: ' + (references ? 'six Ref2VA sections (the prompt cites gallery files)' : 'three text-only fields (no gallery file cited)'),
        ];
        speakers.forEach((speaker, i) => {
            preview.push(`Speaker ${speaker.index} ${speaker.id}: ${speaker.voiceOver ? 'off-screen voice-over' : 'on camera'}; `
                + `voice ${speaker.voice || 'from the description (AI)'}; look ${speaker.look || 'from the description'}; about ${speech[i].toFixed(1)} s of speech.`);
        });
        preview.push(`Suggested length: ${formatG(suggested)} s = ${h3FramesForSeconds(suggested)} frames at 24 fps (too long and the speaker fills the time, too short and the line is rushed).`);
        if (references) {
            preview.push('Gallery tokens: @audioN is the Nth audio card and @imageN the Nth image card; the gallery adapters turn them into <Audio n> / <Picture n> (audio numbers move up by one for each reference video with sound). Files in the gallery that the prompt does not cite still condition the run.');
        }
        for (let text of warnings) {
            preview.push(`Note: ${text}`);
        }
        return { prompt: prompt, preview: preview.join('\n'), suggestedSeconds: suggested };
    }

    root.SECoursesMiniMaxH3Dialogue = {
        buildDialoguePrompt, h3FramesForSeconds, estimateSpeechSeconds, emphasizedWords, formatG,
        LANGUAGES, VOICE_SOURCES, LOOK_SOURCES, SPEAKER_MODES, CAMERAS, PROMPT_FORMATS, DEFAULTS,
    };
})(typeof globalThis !== 'undefined' ? globalThis : window);
// END SECoursesMiniMaxH3Dialogue builder

/** The "Dialogue" form beside the prompt: the fields of the ComfyUI Dialogue Line Builder node, a live preview of the exact
 * prompt, and a button that writes it into the prompt box (optionally with the suggested length in frames). */
class MiniMaxH3DialoguePopup {
    static lastValues = null;

    static tips = {
        line: "The exact words of the first speaker, kept word for word inside <d>[Language] ...</d>. Wrap a word in *asterisks* to stress it, eg 'I said *now*, not later.' Example ad line: 'Fresh roast. Ready *before* you are.'",
        delivery: "How the line is spoken, eg 'slow, gravelly and tired' or 'bright and confident, a smile in the voice, slows down on the last word'. With an AI voice, describe the voice here too (pitch, age, accent). Empty = left out.",
        character: "Optional: who speaks, eg 'a man in his fifties with a grey beard and a worn leather jacket'. Helps the voice and the acting fit the person. Empty = left out.",
        scene: "Optional: where it happens, the look of the film and what the speakers do, eg 'Two men wait at a rain-soaked bus stop at night, lit by a flickering street lamp.' Context gives livelier line reads. Empty = left out.",
        sound_effects: "Optional ambience and sounds, eg 'steady rain on the shelter roof, a distant car passing'. Empty = quiet room tone.",
        language: 'Language of the spoken lines (the languages MiniMax H3 documents as stable). The rest of the prompt stays in English.',
        voice_source: "Whose voice speaks. '@audio1 voice reference' uses the first audio attachment for the voice timbre only (its words are not copied); '@audio2' the second. 'AI voice from the description' lets the model create the voice from the character and delivery fields. Two voices bind reliably in one clip; keep it to two.",
        look_source: "Optional face and clothing for this speaker from an attached image (eg '@image1 look reference' = the first image), for video with lip sync. Leave 'look from the description' for audio-only takes.",
        speaker_mode: "'on camera (lips move)' for a visible speaker whose lips are synced. 'off-screen voice-over' for a narrator who is heard but not seen speaking (ad voice-overs).",
        line_2: "Optional answer of a second speaker, eg 'And go where? This is *home*.' Leave empty for a single speaker.",
        delivery_2: 'How the second speaker says the answer.',
        character_2: "Optional: who the second speaker is, eg 'a young man in a dark hoodie'.",
        camera: "Framing for video. Two on-camera speakers are placed left (first) and right (second) so each voice lands on the right face. Choose 'as written in the scene field' to describe the camera yourself.",
        prompt_format: 'auto: the six reference sections when the prompt cites an attachment (@audio / @image), else the three text-only fields.',
        extra_prompt: "Optional text added at the end of the scene description, before the sound sections (eg a lighting note or a further shot). '@' attachment tokens work here.",
    };

    constructor(onWrite) {
        if (MiniMaxH3DialoguePopup.active) {
            MiniMaxH3DialoguePopup.active.close();
        }
        MiniMaxH3DialoguePopup.active = this;
        this.onWrite = onWrite;
        this.inputs = {};
        this.result = null;
        this.build();
        this.refresh();
    }

    /** The frame-count parameter the clip length goes to: Video Frames in the Image To Video flow, else Text2Video Frames. */
    static framesInput() {
        if (typeof minimaxH3VideoModelSelected === 'function' && minimaxH3VideoModelSelected()) {
            let video = document.getElementById('input_videoframes');
            if (video) {
                return { input: video, label: 'Video Frames' };
            }
        }
        let text = document.getElementById('input_textvideoframes');
        return text ? { input: text, label: 'Text2Video Frames' } : null;
    }

    field(key, label, kind, choices = null) {
        let wrap = createDiv(null, `minimax-h3-dialogue-field minimax-h3-dialogue-field-${kind}`);
        let caption = document.createElement('label');
        caption.className = 'minimax-h3-dialogue-label';
        caption.textContent = label;
        caption.title = MiniMaxH3DialoguePopup.tips[key] || '';
        let input;
        if (kind === 'select') {
            input = document.createElement('select');
            for (let choice of choices) {
                let option = document.createElement('option');
                option.value = choice;
                option.textContent = choice;
                input.appendChild(option);
            }
        }
        else if (kind === 'area') {
            input = document.createElement('textarea');
            input.rows = 2;
        }
        else {
            input = document.createElement('input');
            input.type = 'text';
        }
        input.className = 'minimax-h3-dialogue-input';
        input.title = caption.title;
        let saved = MiniMaxH3DialoguePopup.lastValues;
        input.value = saved && key in saved ? saved[key] : SECoursesMiniMaxH3Dialogue.DEFAULTS[key];
        input.addEventListener('input', () => this.refresh());
        input.addEventListener('change', () => this.refresh());
        caption.appendChild(input);
        wrap.appendChild(caption);
        this.inputs[key] = input;
        return wrap;
    }

    build() {
        let D = SECoursesMiniMaxH3Dialogue;
        this.modal = createDiv(null, 'secourses-trim-modal minimax-h3-dialogue-modal');
        let panel = createDiv(null, 'secourses-trim-panel minimax-h3-dialogue-panel');

        let head = createDiv(null, 'secourses-trim-head');
        let title = createSpan(null, 'secourses-trim-title');
        title.textContent = '💬 MiniMax H3 Dialogue';
        let note = createSpan(null, 'secourses-trim-filename');
        note.textContent = 'Writes the spoken line(s) as a complete MiniMax H3 prompt';
        let close = document.createElement('button');
        close.type = 'button';
        close.className = 'secourses-trim-close';
        close.innerHTML = '&times;';
        close.title = 'Close without writing';
        close.addEventListener('click', () => this.close());
        head.append(title, note, close);

        let first = createDiv(null, 'minimax-h3-dialogue-grid');
        first.append(
            this.field('line', 'Line', 'area'),
            this.field('delivery', 'Delivery', 'text'),
            this.field('character', 'Character', 'text'),
            this.field('voice_source', 'Voice source', 'select', D.VOICE_SOURCES),
            this.field('look_source', 'Look source', 'select', D.LOOK_SOURCES),
            this.field('speaker_mode', 'Speaker mode', 'select', D.SPEAKER_MODES),
        );
        let scene = createDiv(null, 'minimax-h3-dialogue-grid');
        scene.append(
            this.field('scene', 'Scene', 'area'),
            this.field('sound_effects', 'Sound effects', 'text'),
            this.field('language', 'Language', 'select', D.LANGUAGES),
            this.field('camera', 'Camera', 'select', D.CAMERAS),
        );
        let second = document.createElement('details');
        second.className = 'minimax-h3-dialogue-section';
        let secondSummary = document.createElement('summary');
        secondSummary.textContent = 'Second speaker (optional)';
        let secondGrid = createDiv(null, 'minimax-h3-dialogue-grid');
        secondGrid.append(
            this.field('line_2', 'Line 2', 'area'),
            this.field('delivery_2', 'Delivery 2', 'text'),
            this.field('character_2', 'Character 2', 'text'),
            this.field('voice_source_2', 'Voice source 2', 'select', D.VOICE_SOURCES),
            this.field('look_source_2', 'Look source 2', 'select', D.LOOK_SOURCES),
            this.field('speaker_mode_2', 'Speaker mode 2', 'select', D.SPEAKER_MODES),
        );
        second.append(secondSummary, secondGrid);
        second.open = Boolean(this.inputs.line_2.value.trim());
        let advanced = document.createElement('details');
        advanced.className = 'minimax-h3-dialogue-section';
        let advancedSummary = document.createElement('summary');
        advancedSummary.textContent = 'Prompt format and extra text';
        let advancedGrid = createDiv(null, 'minimax-h3-dialogue-grid');
        advancedGrid.append(
            this.field('prompt_format', 'Prompt format', 'select', D.PROMPT_FORMATS),
            this.field('extra_prompt', 'Extra prompt', 'area'),
        );
        advanced.append(advancedSummary, advancedGrid);

        this.output = document.createElement('textarea');
        this.output.className = 'minimax-h3-dialogue-output';
        this.output.readOnly = true;
        this.output.rows = 9;
        this.output.title = 'The exact prompt that is written into the prompt box.';
        this.previewText = createDiv(null, 'minimax-h3-dialogue-preview');

        let actions = createDiv(null, 'secourses-trim-actions');
        let framesLabel = document.createElement('label');
        framesLabel.className = 'secourses-trim-label';
        this.setFrames = document.createElement('input');
        this.setFrames.type = 'checkbox';
        this.setFrames.checked = MiniMaxH3DialoguePopup.lastValues?.set_frames ?? true;
        this.framesText = createSpan(null, '');
        framesLabel.append(this.setFrames, this.framesText);
        let write = document.createElement('button');
        write.type = 'button';
        write.className = 'basic-button secourses-trim-add';
        write.textContent = 'Write To Prompt';
        write.title = 'Replace the prompt with the text shown above';
        write.addEventListener('click', () => this.write());
        this.writeButton = write;
        let cancel = document.createElement('button');
        cancel.type = 'button';
        cancel.className = 'basic-button';
        cancel.textContent = 'Cancel';
        cancel.addEventListener('click', () => this.close());
        actions.append(framesLabel, write, cancel);

        panel.append(head, first, scene, second, advanced, this.output, this.previewText, actions);
        this.modal.appendChild(panel);
        this.modal.addEventListener('mousedown', (event) => {
            if (event.target === this.modal) {
                this.close();
            }
        });
        this.keyHandler = (event) => {
            if (event.key === 'Escape') {
                this.close();
            }
        };
        document.addEventListener('keydown', this.keyHandler);
        document.body.appendChild(this.modal);
        this.inputs.line.focus();
    }

    values() {
        let values = {};
        for (let [key, input] of Object.entries(this.inputs)) {
            values[key] = input.value;
        }
        return values;
    }

    refresh() {
        try {
            this.result = SECoursesMiniMaxH3Dialogue.buildDialoguePrompt(this.values());
            this.output.value = this.result.prompt;
            this.previewText.textContent = this.result.preview;
            this.previewText.classList.remove('minimax-h3-dialogue-error');
            this.writeButton.disabled = false;
        }
        catch (error) {
            this.result = null;
            this.output.value = '';
            this.previewText.textContent = `${error?.message || error}`;
            this.previewText.classList.add('minimax-h3-dialogue-error');
            this.writeButton.disabled = true;
        }
        let target = MiniMaxH3DialoguePopup.framesInput();
        if (this.result && target) {
            let frames = SECoursesMiniMaxH3Dialogue.h3FramesForSeconds(this.result.suggestedSeconds);
            this.framesText.textContent = `Also set ${target.label} to ${frames} (${SECoursesMiniMaxH3Dialogue.formatG(this.result.suggestedSeconds)} s, the suggested length)`;
            this.setFrames.disabled = false;
        }
        else {
            this.framesText.textContent = target ? `Also set ${target.label} to the suggested length` : 'No frame count parameter is shown for this model';
            this.setFrames.disabled = !target;
        }
    }

    write() {
        if (!this.result) {
            return;
        }
        MiniMaxH3DialoguePopup.lastValues = { ...this.values(), set_frames: this.setFrames.checked };
        let frames = null;
        let target = MiniMaxH3DialoguePopup.framesInput();
        if (target && this.setFrames.checked) {
            frames = SECoursesMiniMaxH3Dialogue.h3FramesForSeconds(this.result.suggestedSeconds);
        }
        this.onWrite(this.result.prompt, frames, target?.input);
        this.close();
    }

    close() {
        document.removeEventListener('keydown', this.keyHandler);
        this.modal?.remove();
        if (MiniMaxH3DialoguePopup.active === this) {
            MiniMaxH3DialoguePopup.active = null;
        }
    }
}
