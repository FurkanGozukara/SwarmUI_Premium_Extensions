/** SenseNova Realita: show the controls only for Realita models (Swarm classes the files as MiniMax H3, so the file name
 * identifies them, as on the server). */
function sensenovaRealitaModelSelected() {
    let name = `${currentModelHelper?.curModel || ''}`.toLowerCase().replaceAll('-', '_').replaceAll(' ', '_');
    return name.includes('sensenova_realita');
}

/** Controls of the MiniMaxH3References extension that a Realita video never uses. They would show because Realita is a
 * MiniMax H3 model, and a recording put into Init Audio there would be ignored. */
let sensenovaRealitaUnusedH3Features = [
    'secourses_h3_tela', 'minimax_h3_speed', 'minimax_h3_low_vram', 'minimax_h3_face_inpaint', 'minimax_h3_init_audio',
    'minimax_h3_sampling_shifts', 'secourses_h3_long_lip_sync', 'secourses_h3_mouth_pass', 'minimax_h3_genjutsu',
    'minimax_h3_director_upscale', 'minimax_h3_fast_motion', 'secourses_h3_director_finish', 'minimax_h3_refmods'
];

/** The rest of those controls has no feature flag of its own, so a style hides them while a Realita model is selected: the
 * video length follows the words or the recording, so the token estimate of a MiniMax H3 video would be wrong here. */
let sensenovaRealitaStyle = document.createElement('style');
sensenovaRealitaStyle.textContent = `
    body.sensenova-realita-selected :is(.auto-input:has(#input_minimaxhaudioonly), .auto-input:has(#input_minimaxhvideodecoder),
        #auto-group-minimaxhreferences, .minimax-h3-prompt-reference-toolbar .secourses-token-meter,
        .minimax-h3-prompt-reference-dialogue, .minimax-h3-prompt-reference-hint) { display: none !important; }`;
document.head.appendChild(sensenovaRealitaStyle);

let sensenovaRealitaFeatureSeen = false;
featureSetChangers.push(() => {
    let flag = 'secourses_sensenova_realita';
    document.body.classList.toggle('sensenova-realita-selected', sensenovaRealitaModelSelected());
    sensenovaRealitaFeatureSeen ||= currentBackendFeatureSet.includes(flag);
    if (!sensenovaRealitaFeatureSeen) {
        return [[], []];
    }
    return sensenovaRealitaModelSelected() ? [[flag], sensenovaRealitaUnusedH3Features] : [[], [flag]];
});
