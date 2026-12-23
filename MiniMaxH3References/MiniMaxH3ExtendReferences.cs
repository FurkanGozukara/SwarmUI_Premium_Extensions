using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Newtonsoft.Json.Linq;
using SwarmUI.Builtin_ComfyUIBackend;
using SwarmUI.Text2Image;
using SwarmUI.Utils;

namespace FurkanGozukara.SwarmExtensions.MiniMaxH3References;

/// <summary>Long MiniMax H3 videos with references: every "&lt;extend:frames&gt;" part of the prompt is rendered by the same model, LoRAs,
/// sampler and references as the first part, continues from the last frames and sound of the part before it, and is joined to it.
/// SwarmUI's own Extend Video needs an image-to-video model (FL2VA) and knows no references; it still runs when a Video Extend Model is
/// chosen or nothing is attached.</summary>
public partial class MiniMaxH3ReferencesExtension
{
    /// <summary>MiniMax H3's native frame-guide lengths (17k+5), the same choices as Continue From Last Video Frames.</summary>
    private static readonly int[] ExtendOverlaps = [5, 22, 39, 56];

    /// <summary>Frames of the part before that every new part repeats when Video Extend Frame Overlap is not one of the lengths above.</summary>
    public const int DefaultExtendOverlap = 22;

    /// <summary>The joining node takes 50 clips: the first part, then two for every part after it.</summary>
    private const int MaxExtendParts = 24;

    private const string ColorTransferFeatureId = "minimax_h3_color_transfer", JoinSoundFeatureId = "minimax_h3_join_sound";

    /// <summary>Seconds of the repeated sound in which one part fades into the next: a bare cut clicks when it falls into a loud sound.</summary>
    private const double ExtendCrossfade = 0.05;

    /// <summary>MiniMax H3 renders at 24 FPS and has 40 audio latents per second.</summary>
    private const double ExtendFps = 24.0, AudioLatentsPerSecond = 40.0;

    /// <summary>Seconds of sound a part of this many frames has. The audio grid is not the frame grid, so some lengths (eg 362 frames)
    /// end up to 12.5 ms before their last frame; the next part then starts that much earlier, inside the sound it repeats.</summary>
    private static double SoundSeconds(int frames) => Math.Min(frames / ExtendFps, Math.Round(frames / ExtendFps * AudioLatentsPerSecond) / AudioLatentsPerSecond);

    /// <summary>Translates the @image1 / @video1 / @audio1 tokens of any part with the attachments of this generation (set by ApplyReferences).</summary>
    private static readonly ConditionalWeakTable<WorkflowGenerator, Func<string, string>> ReferencePromptTranslators = new();

    /// <summary>Bundled node of the sound join. Runs before the backends start (OnPreInit).</summary>
    private void RegisterExtendNodes()
    {
        string nodes = Path.GetFullPath(Path.Combine(FilePath, "ComfyNodes"));
        if (Directory.Exists(nodes) && !ComfyUISelfStartBackend.CustomNodePaths.Contains(nodes))
        {
            ComfyUISelfStartBackend.CustomNodePaths.Add(nodes);
        }
        ComfyUIBackendExtension.NodeToFeatureMap["SwarmMiniMaxH3JoinSound"] = JoinSoundFeatureId;
        ComfyUIBackendExtension.NodeToFeatureMap["ColorTransfer"] = ColorTransferFeatureId;
    }

    private static void RegisterExtendSteps()
    {
        WorkflowGenerator.AddStep(CheckExtendRequest, -7.93);
        List<WorkflowGenerator.WorkflowGenStep> steps = WorkflowGenerator.Steps;
        bool wrapped = WrapCoreStep(steps, 12, original => g =>
        {
            if (!ExtendWithReferences(g))
            {
                original(g);
            }
        });
        WorkflowGenerator.Steps = [.. steps.OrderBy(step => step.Priority)];
        if (!wrapped)
        {
            Logs.Warning("MiniMax H3 References: could not find SwarmUI's Extend Video step (priority 12); <extend:> parts cannot use the references.");
        }
    }

    private static bool ReferenceExtendRequested(WorkflowGenerator g)
    {
        return g.UserInput.Get(T2IParamTypes.Prompt, "").Contains("<extend:")
            && g.UserInput.Get(Enabled, false) && !g.UserInput.Get(AudioOnly, false)
            && !g.UserInput.TryGet(T2IParamTypes.VideoExtendModel, out T2IModel _)
            && g.IsMiniMaxH3() && HasAttachedReferences(g);
    }

    /// <summary>The prompt of the first part: everything before the first &lt;extend:&gt;.</summary>
    private static string FirstPartPrompt(string prompt) => prompt.Contains("<extend:") ? new PromptRegion(prompt).GlobalPrompt : prompt;

    private static List<(int Frames, string Prompt)> ExtendParts(WorkflowGenerator g, int overlap)
    {
        List<(int, string)> parts = [];
        foreach (PromptRegion.Part part in new PromptRegion(g.UserInput.Get(T2IParamTypes.Prompt, "")).Parts.Where(p => p.Type == PromptRegion.PartType.Extend))
        {
            if (!int.TryParse(part.DataText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int frames) || frames <= overlap)
            {
                throw new SwarmUserErrorException($"<extend:{part.DataText}> needs a frame count above its {overlap} repeated frames, eg <extend:124> (about 5 seconds), <extend:243> (10) or <extend:362> (15).");
            }
            parts.Add((WorkflowGenerator.MiniMaxH3AlignFrames(frames), part.Prompt.Trim()));
        }
        if (parts.Count > MaxExtendParts)
        {
            throw new SwarmUserErrorException($"This prompt has {parts.Count} <extend:> parts; one video takes up to {MaxExtendParts}.");
        }
        return parts;
    }

    private static int ExtendOverlap(WorkflowGenerator g)
    {
        int overlap = g.UserInput.Get(T2IParamTypes.VideoExtendFrameOverlap, DefaultExtendOverlap);
        return ExtendOverlaps.Contains(overlap) ? overlap : DefaultExtendOverlap;
    }

    /// <summary>Early (-7.93): refuse what cannot follow several parts, before any graph is built.</summary>
    private static void CheckExtendRequest(WorkflowGenerator g)
    {
        if (!ReferenceExtendRequested(g))
        {
            return;
        }
        string conflict = null;
        if (g.UserInput.TryGet(T2IParamTypes.VideoModel, out T2IModel _))
        {
            conflict = "the Image To Video group";
        }
        else if (g.UserInput.TryGet(InitAudio, out _))
        {
            conflict = "Init Audio (it sets one soundtrack for one part; attach a voice as an @audio reference instead)";
        }
        else if (g.UserInput.Get(GenjutsuEnabled, false))
        {
            conflict = "MiniMax H3 Genjutsu (its length is the source clip's)";
        }
        else if (g.UserInput.Get(FaceInpaint, false))
        {
            conflict = "Video Face Inpainting (it refines one sampled part)";
        }
        else if (DirectorPassRequested(g) || DirectorCompareRequested(g))
        {
            conflict = "MiniMax H3 Upscale, Fast Motion Fix or Save Before After Compare (they follow one sampled part; RTX Upscale and Smooth FPS work)";
        }
        if (conflict is not null)
        {
            throw new SwarmUserErrorException($"<extend:> with MiniMax H3 References cannot run with {conflict}. Turn one of them off.");
        }
        ExtendParts(g, ExtendOverlap(g));
    }

    /// <summary>In place of SwarmUI's Extend Video (12). Returns false when this generation is not a reference one, so the core step runs.</summary>
    private static bool ExtendWithReferences(WorkflowGenerator g)
    {
        if (!ReferenceExtendRequested(g) || !ReferencePromptTranslators.TryGetValue(g, out Func<string, string> translate))
        {
            return false;
        }
        int overlap = ExtendOverlap(g);
        List<(int Frames, string Prompt)> parts = ExtendParts(g, overlap);
        List<JObject> samplers = [.. g.Workflow.Properties().Select(p => (JObject)p.Value)
            .Where(node => TelaSamplerClasses.Contains($"{node["class_type"]}") && node["inputs"]?["positive"] is JArray)];
        List<JObject> references = [.. g.Workflow.Properties().Select(p => (JObject)p.Value).Where(node => $"{node["class_type"]}" == "MiniMaxH3ReferenceToVideo")];
        if (samplers.Count != 1 || references.Count != 1)
        {
            throw new SwarmUserErrorException($"<extend:> with MiniMax H3 References needs one plain MiniMax H3 pass, but this generation has {samplers.Count} samplers. Turn off the refiner and other extra passes.");
        }
        JObject firstSampler = samplers[0], firstReferences = references[0];
        long seed = g.UserInput.Get(T2IParamTypes.Seed) + 600; // the core's Extend Video seeds

        WGNodeData DecodedSound(WGNodeData media)
        {
            return media.AttachedAudio is null || media.AttachedAudio.DataType == WGNodeData.DT_AUDIO || g.CurrentAudioVae is null
                ? media.AttachedAudio : media.AttachedAudio.DecodeLatents(g.CurrentAudioVae, true);
        }
        JArray CutSound(WGNodeData sound, double start, double seconds)
        {
            string cut = g.CreateNode("TrimAudioDuration", new JObject() { ["audio"] = sound.Path, ["start_index"] = start, ["duration"] = seconds });
            return WorkflowGenerator.NodePath(cut, 0);
        }
        JArray JoinSound(JArray before, WGNodeData sound, double start, double seconds)
        {
            string joined = g.Features.Contains(JoinSoundFeatureId)
                ? g.CreateNode("SwarmMiniMaxH3JoinSound", new JObject() { ["audio1"] = before, ["audio2"] = CutSound(sound, start - ExtendCrossfade, seconds + ExtendCrossfade), ["crossfade_seconds"] = ExtendCrossfade })
                : g.CreateNode("AudioConcat", new JObject() { ["audio1"] = before, ["audio2"] = CutSound(sound, start, seconds), ["direction"] = "after" });
            return WorkflowGenerator.NodePath(joined, 0);
        }
        JArray CutFrames(WGNodeData video, int startFrame, int frames)
        {
            string cut = g.CreateNode("ImageFromBatch", new JObject() { ["image"] = video.Path, ["batch_index"] = startFrame, ["length"] = frames });
            return WorkflowGenerator.NodePath(cut, 0);
        }

        // The first frame after the repeated ones often comes out brighter than its neighbours (a one-frame flash, strongest at small
        // sizes): give it the average colours of the frame before and the frame after it.
        JArray FirstNewFrame(WGNodeData previous, int previousFrames, WGNodeData part)
        {
            JArray frame = CutFrames(part, overlap, 1);
            if (!g.Features.Contains(ColorTransferFeatureId))
            {
                return frame;
            }
            string neighbours = g.CreateNode("BatchImagesNode", new JObject() { ["images.image0"] = CutFrames(previous, previousFrames - 1, 1), ["images.image1"] = CutFrames(part, overlap + 1, 1) });
            string matched = g.CreateNode("ColorTransfer", new JObject()
            {
                ["image_target"] = frame,
                ["image_ref"] = WorkflowGenerator.NodePath(neighbours, 0),
                ["method"] = "mkl_lab",
                ["source_stats"] = "uniform",
                ["strength"] = 1.0
            });
            return WorkflowGenerator.NodePath(matched, 0);
        }

        g.CurrentMedia = g.CurrentMedia.AsRawImage(g.CurrentVae);
        WGNodeData last = g.CurrentMedia;
        int lastFrames = WorkflowGenerator.MiniMaxH3AlignFrames(g.UserInput.Get(T2IParamTypes.Text2VideoFrames, 124));
        if (lastFrames <= overlap)
        {
            throw new SwarmUserErrorException($"Text2Video Frames ({lastFrames}) must be above the {overlap} frames that the next <extend:> part repeats.");
        }
        int totalFrames = lastFrames;
        WGNodeData lastSound = DecodedSound(last);
        JArray joinedSound = lastSound is null ? null : CutSound(lastSound, 0, SoundSeconds(lastFrames));
        JObject joinedFrames = new() { ["images.image0"] = last.Path };
        for (int i = 0; i < parts.Count; i++)
        {
            (int frames, string prompt) = parts[i];
            JObject referenceInputs = (JObject)firstReferences["inputs"].DeepClone();
            referenceInputs["prompt"] = translate(prompt);
            referenceInputs["length"] = frames;
            string conditioned = g.CreateNode("MiniMaxH3ReferenceToVideo", referenceInputs);
            JObject guideInputs = new()
            {
                ["positive"] = WorkflowGenerator.NodePath(conditioned, 0),
                ["vae"] = g.CurrentVae.Path,
                ["latent"] = WorkflowGenerator.NodePath(conditioned, 1),
                ["image"] = CutFrames(last, lastFrames - overlap, overlap),
                ["frame_idx"] = 0
            };
            if (lastSound is not null)
            {
                guideInputs["audio"] = CutSound(lastSound, (lastFrames - overlap) / ExtendFps, overlap / ExtendFps);
                guideInputs["audio_vae"] = g.CurrentAudioVae.Path;
            }
            string guide = g.CreateNode("MiniMaxH3AddGuide", guideInputs);
            JObject samplerInputs = (JObject)firstSampler["inputs"].DeepClone();
            samplerInputs["positive"] = WorkflowGenerator.NodePath(guide, 0);
            samplerInputs["latent_image"] = WorkflowGenerator.NodePath(conditioned, 1);
            samplerInputs[samplerInputs.ContainsKey("noise_seed") ? "noise_seed" : "seed"] = seed + i + 1;
            string sampled = g.CreateNode($"{firstSampler["class_type"]}", samplerInputs);
            WGNodeData part = new WGNodeData(WorkflowGenerator.NodePath(sampled, 0), g, WGNodeData.DT_LATENT_AUDIOVIDEO, g.CurrentModel.Compat)
            {
                Width = last.Width,
                Height = last.Height,
                Frames = frames,
                FPS = last.FPS
            };
            double soundStart = overlap / ExtendFps - (lastFrames / ExtendFps - SoundSeconds(lastFrames));
            (WGNodeData previous, int previousFrames) = (last, lastFrames);
            last = part.AsRawImage(g.CurrentVae);
            lastFrames = frames;
            lastSound = DecodedSound(last);
            if (g.UserInput.Get(T2IParamTypes.OutputIntermediateImages, false))
            {
                last.SaveOutput(g.CurrentVae, g.CurrentAudioVae, g.GetStableDynamicID(50000, 0));
            }
            joinedFrames[$"images.image{joinedFrames.Count}"] = FirstNewFrame(previous, previousFrames, last);
            joinedFrames[$"images.image{joinedFrames.Count}"] = CutFrames(last, overlap + 1, frames - overlap - 1);
            if (joinedSound is not null && lastSound is not null)
            {
                joinedSound = JoinSound(joinedSound, lastSound, soundStart, SoundSeconds(frames) - soundStart);
            }
            totalFrames += frames - overlap;
        }
        string video = g.CreateNode("BatchImagesNode", joinedFrames);
        WGNodeData result = g.CurrentMedia.WithPath(WorkflowGenerator.NodePath(video, 0), WGNodeData.DT_VIDEO);
        result.Frames = totalFrames;
        result.AttachedAudio = joinedSound is null ? null : new WGNodeData(joinedSound, g, WGNodeData.DT_AUDIO, g.CurrentAudioVae.Compat);
        g.CurrentMedia = result;
        // the core's final cleanup (50) leaves frame interpolation to the extend step
        if (g.UserInput.TryGet(ComfyUIBackendExtension.VideoFrameInterpolationMethod, out string method)
            && g.UserInput.TryGet(ComfyUIBackendExtension.VideoFrameInterpolationMultiplier, out int multiplier) && multiplier > 1)
        {
            int fps = (g.CurrentMedia.GetRawFPS() ?? g.Text2VideoFPS()) * multiplier;
            g.CurrentMedia = g.CurrentMedia.WithPath(g.DoInterpolation(g.CurrentMedia.Path, method, multiplier));
            g.CurrentMedia.FPS = fps;
            g.CurrentMedia.Frames = null;
            g.T2VFPSOverride = fps;
        }
        Logs.Info($"MiniMax H3 References: {parts.Count} <extend:> part(s) use the same references; each continues from the last {overlap} frames{(lastSound is null ? "" : " and their sound")}. The joined video has {totalFrames} frames (about {totalFrames / ExtendFps:0.#} seconds).");
        return true;
    }
}
