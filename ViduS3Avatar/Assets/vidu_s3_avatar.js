/** Vidu S3 Avatar: show the controls only for Vidu S3 Avatar Mini models (Swarm does not know the architecture, so the
 * file name identifies it, as on the server). */
function viduS3AvatarModelSelected() {
    let name = `${currentModelHelper?.curModel || ''}`.toLowerCase().replaceAll('-', '_').replaceAll(' ', '_');
    return name.includes('vidu_s3_avatar_mini');
}

let viduS3AvatarFeatureSeen = false;
featureSetChangers.push(() => {
    let flag = 'secourses_vidu_s3_avatar';
    viduS3AvatarFeatureSeen ||= currentBackendFeatureSet.includes(flag);
    if (!viduS3AvatarFeatureSeen) {
        return [[], []];
    }
    return viduS3AvatarModelSelected() ? [[flag], []] : [[], [flag]];
});
