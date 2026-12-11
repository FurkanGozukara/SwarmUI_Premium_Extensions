// Parity of the SwarmUI MiniMax H3 Dialogue helper with the ComfyUI Dialogue Line Builder node.
// Runs the builder block of MiniMaxH3References/Assets/minimax_h3_prompt_references.js (the exact shipped code) on every
// case of fixtures.json (written by make_fixtures.py from FoleyExtension's director_dialogue.py) and compares the prompt,
// the preview, the suggested seconds, the frame count and the error text.
// usage: node dialogue_parity.test.mjs
import { readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import vm from 'node:vm';

const here = dirname(fileURLToPath(import.meta.url));
const source = readFileSync(join(here, '../../MiniMaxH3References/Assets/minimax_h3_prompt_references.js'), 'utf8').replace(/\r\n/g, '\n');
const begin = source.indexOf('// BEGIN SECoursesMiniMaxH3Dialogue builder');
const end = source.indexOf('// END SECoursesMiniMaxH3Dialogue builder');
if (begin < 0 || end < begin) {
    throw new Error('Dialogue builder markers not found');
}
const context = { globalThis: undefined };
context.globalThis = context;
vm.runInNewContext(source.slice(begin, end), context);
const D = context.SECoursesMiniMaxH3Dialogue;
const fixtures = JSON.parse(readFileSync(join(here, 'fixtures.json'), 'utf8'));

let failed = 0;
for (const fixture of fixtures) {
    let got;
    try {
        const result = D.buildDialoguePrompt(fixture.args);
        got = { prompt: result.prompt, preview: result.preview, suggestedSeconds: result.suggestedSeconds, frames: D.h3FramesForSeconds(result.suggestedSeconds) };
    }
    catch (error) {
        got = { error: error.message };
    }
    const want = fixture.expected ?? { error: fixture.error };
    const problems = [];
    for (const key of Object.keys(want)) {
        if (got[key] !== want[key]) {
            problems.push(`${key}:\n  python: ${JSON.stringify(want[key])}\n  js:     ${JSON.stringify(got[key])}`);
        }
    }
    if (problems.length) {
        failed++;
        console.log(`FAIL ${fixture.name}\n${problems.join('\n')}`);
    }
    else {
        console.log(`ok   ${fixture.name}${want.error ? ' (error text matches)' : ` (${want.prompt.length} chars, ${want.frames} frames)`}`);
    }
}
console.log(`${fixtures.length - failed}/${fixtures.length} cases identical`);
process.exit(failed ? 1 : 0);
