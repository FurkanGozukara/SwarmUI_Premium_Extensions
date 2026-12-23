// SECourses: the box of an empty image, audio or video field of a selected preset stays usable.
//
// A selected preset card dims every parameter it sets and marks it as overridden. An empty media field of a preset (such
// as Init Image) sets nothing: the server keeps the file the user adds (see PresetEmptyMedia.cs). Its box must not look
// blocked, because some of these presets need exactly that file (eg MiniMax H3 Long Lip Sync - First Frame).

/** Takes the "overridden" mark off each media parameter for which every selected preset that names it has an empty value. */
function secoursesUnmarkEmptyPresetMedia() {
    for (let param of gen_param_types || []) {
        if (param.type != 'image' && param.type != 'audio' && param.type != 'video') {
            continue;
        }
        let values = currentPresets.map(p => p.param_map[param.id]).filter(v => v !== undefined && v !== null);
        if (values.length == 0 || values.some(v => v !== '')) {
            continue;
        }
        let elem = document.getElementById(`input_${param.id}`);
        let box = elem ? findParentOfClass(elem, 'auto-input') : null;
        if (box) {
            box.classList.remove('preset-overridden');
            box.title = '';
        }
    }
}

if (typeof updatePresetList == 'function') {
    let coreUpdatePresetList = updatePresetList;
    updatePresetList = function() {
        let result = coreUpdatePresetList.apply(this, arguments);
        secoursesUnmarkEmptyPresetMedia();
        return result;
    };
}
