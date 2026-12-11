using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using Newtonsoft.Json.Linq;
using SwarmUI.Builtin_ComfyUIBackend;
using SwarmUI.Text2Image;
using SwarmUI.Utils;

namespace FurkanGozukara.SwarmExtensions.MiniMaxH3References;

/// <summary>"MiniMax H3 Director": optional finishing passes for a MiniMax H3 video, the same recipe as the SECourses ComfyUI
/// MiniMax H3 Director preset.
///
/// Upscale: after the main H3 sampler the latent upscaler enlarges the video latent (same frames, same audio), the stage-1
/// audio is locked into it (MiniMaxH3FaceAudioLock) and a short re-render (ManualSigmas tail, lcm, BasicGuider) adds detail at
/// the new size. The conditioning is reused; only first/last-frame and context guides, which are encoded at the stage-1 size,
/// are encoded again at the new size. Fast Motion Fix (TeaCache's MiniMaxH3FastMotionRerender) replaces the decode: it slows
/// the fast spans down, re-renders them video-to-video and returns real time; with Upscale on it renders at the upscale size
/// and replaces the upscale pass. Finishing (FoleyExtension's SECoursesH3DirectorFinish, IMAGE level) runs on the final frames
/// right before SwarmUI's final save: RTX upscale, anime cadence or smooth FPS, first/last frames and prompt text, and an
/// optional before/after compare video. Everything is off by default, and nothing in the graph changes while it is off.
///
/// The base generation is handled by wrapping the core video decode step (priority 1); the Image To Video pass (a MiniMax H3
/// Video Model, also used by Continue From Last Video Frames) by wrapping the core Image To Video step (priority 11), the same
/// step-wrapping pattern as the Ltxv2LatentUpscale extension.</summary>
public partial class MiniMaxH3ReferencesExtension
{
    /// <summary>Feature id advertised when the backend has ComfyUI's MiniMaxH3LatentUpscaleWithModel node.</summary>
    public const string DirectorUpscaleFeatureId = "minimax_h3_director_upscale";

    /// <summary>Feature id advertised when the backend has MiniMaxH3FaceAudioLock (FurkanGozukara/ComfyUI-TeaCache).</summary>
    public const string DirectorAudioLockFeatureId = "minimax_h3_face_audio_lock";

    /// <summary>Feature id advertised when the backend has MiniMaxH3FastMotionRerender (FurkanGozukara/ComfyUI-TeaCache).</summary>
    public const string FastMotionFeatureId = "minimax_h3_fast_motion";

    /// <summary>Feature id advertised when the backend has SECoursesH3DirectorFinish (FurkanGozukara/FoleyExtension).</summary>
    public const string DirectorFinishFeatureId = "secourses_h3_director_finish";

    /// <summary>The MiniMax H3 latent upscale model of the ComfyUI Director preset (Models/latent_upscale_models).</summary>
    public const string DefaultLatentUpscaler = "minimax_h3_latent_upscaler_3d_conv_v1_bf16.safetensors";

    /// <summary>The 3-step re-render tail of the ComfyUI Pika / Director presets.</summary>
    public const string DirectorTailSigmas = "0.8, 0.571429, 0.333333, 0.0";

    /// <summary>Default noise seed of the upscale / fast motion pass (the same default as the ComfyUI Director preset).</summary>
    public const long DefaultDirectorSeed = 11;

    /// <summary>File name start of the frames and prompt text the finishing node saves under output/H3_Director/frames/.</summary>
    public const string DirectorFilePrefix = "SwarmUI_H3_Director";

    private static readonly string[] FastMotionQualities = ["economy", "balanced", "max quality"];
    private static readonly string[] FastMotionAudioChoices = ["keep original", "blend, favour original", "blend, favour new", "new only"];
    private static readonly string[] FastMotionProfiles = ["jerk", "jerk, camera-compensated", "motion energy", "subject trajectory"];
    private static readonly string[] RtxQualities =
    [
        "ULTRA", "HIGH", "MEDIUM", "LOW", "BICUBIC",
        "HIGHBITRATE_ULTRA", "HIGHBITRATE_HIGH", "HIGHBITRATE_MEDIUM", "HIGHBITRATE_LOW",
        "DENOISE_ULTRA", "DENOISE_HIGH", "DENOISE_MEDIUM", "DENOISE_LOW",
        "DEBLUR_ULTRA", "DEBLUR_HIGH", "DEBLUR_MEDIUM", "DEBLUR_LOW",
        "STREAMING_ULTRA", "STREAMING_MEDIUM"
    ];
    private static readonly string[] CadenceModes = ["auto", "auto twos", "auto threes", "twos", "threes", "fours", "H3 token twos", "H3 token fours", "adaptive"];
    private static readonly string[] CadencePicks = ["sharpest", "first", "middle"];

    /// <summary>Conditioning nodes that encode frames at the size of the latent they are given.</summary>
    private static readonly HashSet<string> SizeBoundConditioning = ["SwarmMiniMaxH3AddKeyframes", "MiniMaxH3AddGuide", "MiniMaxH3ImageToVideo"];

    private static T2IRegisteredParam<bool> DirectorUpscale, FastMotion, RtxUpscale, AnimeCadence, SmoothFps, SaveFirstLastFrames, SavePromptText, SaveCompare;
    private static T2IRegisteredParam<int> UpscaleLongSide;
    private static T2IRegisteredParam<long> DirectorSeed;
    private static T2IRegisteredParam<string> UpscaleModel, DirectorSigmas, DirectorSampler, FastMotionQuality, FastMotionAudio, FastMotionProfile;
    private static T2IRegisteredParam<string> RtxQuality, CadenceMode, CadencePick, CompareMode;
    private static T2IRegisteredParam<double> RtxScale, SmoothFpsTarget;

    /// <summary>Per-generation record of the Director pass, for the before/after compare of the finishing step.</summary>
    private sealed class DirectorState
    {
        /// <summary>The stage-1 audio/video latent the pass started from (null when no pass ran).</summary>
        public JArray StageOneLatent;

        /// <summary>The MiniMax H3 video VAE of the pass.</summary>
        public JArray VideoVae;

        /// <summary>Decoded frames to show as "before" in the compare video (null = decode the stage-1 latent on demand).</summary>
        public JArray BeforeFrames;
    }

    private static readonly ConditionalWeakTable<WorkflowGenerator, DirectorState> DirectorStates = new();

    /// <summary>"MiniMax H3 Director" group: right after the Mouth Pass (-39). The JS side shows each option only while a MiniMax H3
    /// base or Image To Video model is selected and the backend has its node.</summary>
    private static void RegisterDirectorParameters()
    {
        ComfyUIBackendExtension.NodeToFeatureMap["MiniMaxH3LatentUpscaleWithModel"] = DirectorUpscaleFeatureId;
        ComfyUIBackendExtension.NodeToFeatureMap["MiniMaxH3FaceAudioLock"] = DirectorAudioLockFeatureId;
        ComfyUIBackendExtension.NodeToFeatureMap["MiniMaxH3FastMotionRerender"] = FastMotionFeatureId;
        ComfyUIBackendExtension.NodeToFeatureMap["SECoursesH3DirectorFinish"] = DirectorFinishFeatureId;
        T2IParamGroup group = new("MiniMax H3 Director", Open: false, OrderPriority: -38.5,
            Description: "Optional finishing passes for MiniMax H3 videos, the same recipe as the SECourses ComfyUI MiniMax H3 Director preset. "
                + "Upscale makes the finished video bigger and sharper (same frames, same sound). Fast Motion Fix repairs smeared fast action. "
                + "The finishing options (RTX upscale, anime cadence, smooth FPS, saved first/last frames and prompt, before/after compare) run on the final frames. "
                + "Everything is off by default. Tip: to find a good take, leave these off and set Images to 4 or more: image 1 uses Seed, image 2 Seed+1 and so on, "
                + "and the same seed always gives the same video. Then set Seed to the take you like, Images to 1, and turn the options on.");
        DirectorUpscale = T2IParamTypes.Register<bool>(new("MiniMax H3 Upscale",
            "Make the finished video bigger and sharper: a latent upscaler enlarges the video (same frames, the sound stays exactly the same), "
            + "then a short 3-step re-render adds detail at the new size. Costs about one extra short generation at the bigger size.\n"
            + "Needs " + DefaultLatentUpscaler + " in Models/latent_upscale_models. Off (default): no change.",
            "false", IgnoreIf: "false", FeatureFlag: DirectorUpscaleFeatureId, Group: group, OrderPriority: -10, ChangeWeight: 2));
        UpscaleLongSide = T2IParamTypes.Register<int>(new("MiniMax H3 Upscale Long Side",
            "Size of the longer side after the upscale, in pixels. The other side keeps the aspect ratio, and both are rounded to multiples of 32. "
            + "1920 is Full HD class (eg 1376x768 becomes 1920x1088). Must be at least the long side of the video.",
            "1920", Min: 256, Max: 4096, Step: 32, ViewMax: 2560, FeatureFlag: DirectorUpscaleFeatureId, Group: group, OrderPriority: -9, DependNonDefault: DirectorUpscale.Type.ID));
        UpscaleModel = T2IParamTypes.Register<string>(new("MiniMax H3 Upscale Model",
            "The MiniMax H3 latent upscale model, from Models/latent_upscale_models.",
            DefaultLatentUpscaler, GetValues: _ => LatentUpscaleModelChoices(), ValidateValues: false, FeatureFlag: DirectorUpscaleFeatureId, Group: group,
            OrderPriority: -8.5, IsAdvanced: true, DependNonDefault: DirectorUpscale.Type.ID));
        FastMotion = T2IParamTypes.Register<bool>(new("MiniMax H3 Fast Motion Fix",
            "Repair fast action that MiniMax H3 smears (flips, fights, whip pans): the fast parts are slowed down, rendered again from the video, "
            + "and put back to real time exactly. Usually costs 1.3 to 2 times a short re-render.\n"
            + "With MiniMax H3 Upscale on, this pass also does the upscale (it renders at the upscale size). Off (default): no change.",
            "false", IgnoreIf: "false", FeatureFlag: FastMotionFeatureId, Group: group, OrderPriority: -8, ChangeWeight: 2));
        FastMotionQuality = T2IParamTypes.Register<string>(new("MiniMax H3 Fast Motion Quality",
            "How much of the video is slowed down for the fix. economy: the fastest 15%, up to 3x (cheapest). balanced: the fastest 25%, up to 4x. "
            + "max quality: the fastest 30%, up to 4x (slowest).",
            "economy", GetValues: _ => [.. FastMotionQualities], FeatureFlag: FastMotionFeatureId, Group: group, OrderPriority: -7.5, DependNonDefault: FastMotion.Type.ID));
        FastMotionAudio = T2IParamTypes.Register<string>(new("MiniMax H3 Fast Motion Audio",
            "Soundtrack of the fixed video: the original, the re-rendered one, or a blend ('favour original' keeps 75% of the original). "
            + "With Init Audio the init audio is always kept.",
            "blend, favour original", GetValues: _ => [.. FastMotionAudioChoices], FeatureFlag: FastMotionFeatureId, Group: group, OrderPriority: -7, DependNonDefault: FastMotion.Type.ID));
        FastMotionProfile = T2IParamTypes.Register<string>(new("MiniMax H3 Fast Motion Detection",
            "How fast motion is found. jerk: sudden changes (default). jerk, camera-compensated: the same after removing whole-frame camera moves, "
            + "use it for moving cameras. motion energy: plain amount of change. subject trajectory: sudden turns of the main subject.",
            "jerk", GetValues: _ => [.. FastMotionProfiles], FeatureFlag: FastMotionFeatureId, Group: group, OrderPriority: -6.5, IsAdvanced: true, DependNonDefault: FastMotion.Type.ID));
        DirectorSeed = T2IParamTypes.Register<long>(new("MiniMax H3 Upscale Seed",
            "Noise seed of the Upscale and Fast Motion Fix re-render, separate from the main Seed: keep a take you like and vary only this pass. "
            + "-1 = use the main Seed of each image.",
            DefaultDirectorSeed.ToString(CultureInfo.InvariantCulture), IgnoreIf: DefaultDirectorSeed.ToString(CultureInfo.InvariantCulture), Min: -1, Max: uint.MaxValue, Step: 1,
            ViewType: ParamViewType.SEED, FeatureFlag: DirectorUpscaleFeatureId, Group: group, OrderPriority: -6));
        DirectorSampler = T2IParamTypes.Register<string>(new("MiniMax H3 Upscale Sampler",
            "Sampler of the Upscale and Fast Motion Fix re-render. lcm is the tested recipe.",
            "lcm", IgnoreIf: "lcm", GetValues: _ => ComfyUIBackendExtension.Samplers, FeatureFlag: DirectorUpscaleFeatureId, Group: group, OrderPriority: -5.5, IsAdvanced: true));
        DirectorSigmas = T2IParamTypes.Register<string>(new("MiniMax H3 Upscale Sigmas",
            "Noise levels of the Upscale and Fast Motion Fix re-render, comma separated, ending in 0. The default is the tested 3-step tail; "
            + "a higher first value changes more of the video.",
            DirectorTailSigmas, IgnoreIf: DirectorTailSigmas, FeatureFlag: DirectorUpscaleFeatureId, Group: group, OrderPriority: -5, IsAdvanced: true));
        RtxUpscale = T2IParamTypes.Register<bool>(new("MiniMax H3 RTX Upscale",
            "Upscale the final frames with NVIDIA RTX Video Super Resolution (needs an NVIDIA RTX GPU; the nvidia-vfx package installs itself into the backend Python on first use, Python 3.12 or newer). "
            + "Fast; runs after every other pass. Off (default): no change.",
            "false", IgnoreIf: "false", FeatureFlag: DirectorFinishFeatureId, Group: group, OrderPriority: -4));
        RtxScale = T2IParamTypes.Register<double>(new("MiniMax H3 RTX Upscale Scale",
            "How many times bigger the RTX upscale makes the video.",
            "1.5", Min: 1, Max: 4, Step: 0.05, ViewType: ParamViewType.SLIDER, FeatureFlag: DirectorFinishFeatureId, Group: group, OrderPriority: -3.9, DependNonDefault: RtxUpscale.Type.ID));
        RtxQuality = T2IParamTypes.Register<string>(new("MiniMax H3 RTX Upscale Quality",
            "RTX Video Super Resolution quality level. ULTRA is the best; the DENOISE and DEBLUR levels also clean the picture.",
            "ULTRA", GetValues: _ => [.. RtxQualities], FeatureFlag: DirectorFinishFeatureId, Group: group, OrderPriority: -3.8, IsAdvanced: true, DependNonDefault: RtxUpscale.Type.ID));
        AnimeCadence = T2IParamTypes.Register<bool>(new("MiniMax H3 Anime Cadence",
            "Hold each drawing for 2 or 3 frames like hand-drawn animation. For anime and cartoon styles. Off (default): no change.",
            "false", IgnoreIf: "false", FeatureFlag: DirectorFinishFeatureId, Group: group, OrderPriority: -3));
        CadenceMode = T2IParamTypes.Register<string>(new("MiniMax H3 Anime Cadence Mode",
            "auto picks the hold per scene; twos / threes / fours hold every drawing for that many frames; adaptive follows the motion.",
            "auto", GetValues: _ => [.. CadenceModes], FeatureFlag: DirectorFinishFeatureId, Group: group, OrderPriority: -2.9, DependNonDefault: AnimeCadence.Type.ID));
        CadencePick = T2IParamTypes.Register<string>(new("MiniMax H3 Anime Cadence Pick",
            "Which frame of each hold is shown.",
            "sharpest", GetValues: _ => [.. CadencePicks], FeatureFlag: DirectorFinishFeatureId, Group: group, OrderPriority: -2.8, IsAdvanced: true, DependNonDefault: AnimeCadence.Type.ID));
        SmoothFps = T2IParamTypes.Register<bool>(new("MiniMax H3 Smooth FPS",
            "Add in-between frames with RIFE to reach a higher frame rate (smoother motion). Skipped while Anime Cadence is on. "
            + "Do not combine with SwarmUI's own Frame Interpolation. Off (default): no change.",
            "false", IgnoreIf: "false", FeatureFlag: DirectorFinishFeatureId, Group: group, OrderPriority: -2));
        SmoothFpsTarget = T2IParamTypes.Register<double>(new("MiniMax H3 Smooth FPS Target",
            "Frame rate after Smooth FPS. MiniMax H3 videos are 24 FPS.",
            "60", Min: 1, Max: 240, Step: 1, FeatureFlag: DirectorFinishFeatureId, Group: group, OrderPriority: -1.9, DependNonDefault: SmoothFps.Type.ID));
        SaveFirstLastFrames = T2IParamTypes.Register<bool>(new("MiniMax H3 Save First Last Frames",
            "Also save the first and last frame as PNG (output/H3_Director/frames/ on the backend); they also appear with the result. "
            + "Handy to start the next shot from the last frame.",
            "false", IgnoreIf: "false", FeatureFlag: DirectorFinishFeatureId, Group: group, OrderPriority: -1));
        SavePromptText = T2IParamTypes.Register<bool>(new("MiniMax H3 Save Prompt Text",
            "Also save the prompt as a .txt file in output/H3_Director/frames/ on the backend.",
            "false", IgnoreIf: "false", FeatureFlag: DirectorFinishFeatureId, Group: group, OrderPriority: -0.9, IsAdvanced: true));
        SaveCompare = T2IParamTypes.Register<bool>(new("MiniMax H3 Save Before After Compare",
            "Also save a before/after video: the first-stage video next to the finished one. Before is the video before Upscale / Fast Motion Fix "
            + "(or before the finishing options when those are off).",
            "false", IgnoreIf: "false", FeatureFlag: DirectorFinishFeatureId, Group: group, OrderPriority: -0.5));
        CompareMode = T2IParamTypes.Register<string>(new("MiniMax H3 Compare Mode",
            "side by side: both videos next to each other. wipe: one picture split by a moving line.",
            "side by side", GetValues: _ => ["side by side", "wipe"], FeatureFlag: DirectorFinishFeatureId, Group: group, OrderPriority: -0.4, DependNonDefault: SaveCompare.Type.ID));
    }

    /// <summary>The default upscaler first (it may not be installed yet), then every installed latent upscale model.</summary>
    private static List<string> LatentUpscaleModelChoices()
    {
        List<string> choices = [DefaultLatentUpscaler];
        foreach (string entry in ComfyUIBackendExtension.UpscalerModels)
        {
            if (entry.StartsWith("latentmodel-", StringComparison.Ordinal))
            {
                string name = entry["latentmodel-".Length..];
                int display = name.IndexOf("///", StringComparison.Ordinal);
                name = display >= 0 ? name[..display] : name;
                if (!choices.Contains(name))
                {
                    choices.Add(name);
                }
            }
        }
        return choices;
    }

    /// <summary>Wrap the core video decode (1) and Image To Video (11) steps, and add the early check and the finishing step.</summary>
    private static void RegisterDirectorSteps()
    {
        WorkflowGenerator.AddStep(CheckDirectorRequest, -7.94);
        List<WorkflowGenerator.WorkflowGenStep> steps = WorkflowGenerator.Steps;
        bool decodeWrapped = WrapCoreStep(steps, 1, original => g =>
        {
            ApplyDirectorBeforeDecode(g);
            original(g);
            RememberDirectorBeforeFrames(g);
        });
        bool videoWrapped = WrapCoreStep(steps, 11, original => g =>
        {
            HashSet<string> existing = DirectorPassRequested(g) || DirectorCompareRequested(g) ? new HashSet<string>(g.Workflow.Properties().Select(p => p.Name)) : null;
            original(g);
            ApplyDirectorImageToVideo(g, existing);
        });
        WorkflowGenerator.Steps = [.. steps.OrderBy(step => step.Priority)];
        if (!decodeWrapped)
        {
            Logs.Warning("MiniMax H3 Director: could not find SwarmUI's video decode step (priority 1); using separate steps around it.");
            WorkflowGenerator.AddStep(ApplyDirectorBeforeDecode, 0.95);
            WorkflowGenerator.AddStep(RememberDirectorBeforeFrames, 1.05);
        }
        if (!videoWrapped)
        {
            Logs.Warning("MiniMax H3 Director: could not find SwarmUI's Image To Video step (priority 11); the Image To Video pass is not covered.");
        }
        // after Image To Video (11), the mouth pass (13) and SwarmUI's trim / frame interpolation (50), before the final save (100)
        WorkflowGenerator.AddStep(ApplyDirectorFinish, 60);
    }

    private static bool WrapCoreStep(List<WorkflowGenerator.WorkflowGenStep> steps, double priority, Func<Action<WorkflowGenerator>, Action<WorkflowGenerator>> wrap)
    {
        int index = steps.FindIndex(step => Math.Abs(step.Priority - priority) < 0.0001);
        if (index < 0)
        {
            return false;
        }
        steps[index] = new WorkflowGenerator.WorkflowGenStep(wrap(steps[index].Action), priority);
        return true;
    }

    private static bool DirectorPassRequested(WorkflowGenerator g)
    {
        return (g.UserInput.Get(DirectorUpscale, false) || g.UserInput.Get(FastMotion, false)) && !g.UserInput.Get(AudioOnly, false);
    }

    private static bool DirectorFinishRequested(WorkflowGenerator g)
    {
        return g.UserInput.Get(RtxUpscale, false) || g.UserInput.Get(AnimeCadence, false) || g.UserInput.Get(SmoothFps, false)
            || g.UserInput.Get(SaveFirstLastFrames, false) || g.UserInput.Get(SavePromptText, false) || g.UserInput.Get(SaveCompare, false);
    }

    private static bool DirectorCompareRequested(WorkflowGenerator g) => g.UserInput.Get(SaveCompare, false);

    private static bool H3VideoModelSelected(WorkflowGenerator g)
    {
        return IsMiniMaxH3Model(g.UserInput.Get(T2IParamTypes.Model, null))
            || (g.UserInput.TryGet(T2IParamTypes.VideoModel, out T2IModel videoModel) && IsMiniMaxH3Model(videoModel));
    }

    /// <summary>Early (-7.94): refuse combinations the Director passes cannot run with, before any graph is built.</summary>
    private static void CheckDirectorRequest(WorkflowGenerator g)
    {
        bool pass = DirectorPassRequested(g), finish = DirectorFinishRequested(g);
        if (!(pass || finish) || g.UserInput.Get(AudioOnly, false))
        {
            return;
        }
        if (!H3VideoModelSelected(g))
        {
            // A value left over from an earlier preset (or sent by an API client) must not affect other models.
            Logs.Debug("MiniMax H3 Director options are on but no MiniMax H3 model or Video Model is selected; ignoring them.");
            return;
        }
        string conflict = null;
        if (g.UserInput.Get(LongLipSync, false))
        {
            conflict = "MiniMax H3 Long Lip Sync (it renders, decodes and saves the video window by window inside one node)";
        }
        else if (pass && g.UserInput.Get(TelaEnabled, false) && TelaModelSelected(g))
        {
            conflict = "MiniMax H3 Use Tela Engine (the extra pass needs ComfyUI's sampled latent and model)";
        }
        else if (pass && g.UserInput.Get(GenjutsuEnabled, false))
        {
            conflict = "MiniMax H3 Genjutsu (its masked composite and soundtrack follow the first-stage video)";
        }
        if (conflict is not null)
        {
            throw new SwarmUserErrorException($"The MiniMax H3 Director options cannot run with {conflict}. Turn one of them off.");
        }
        bool fastMotion = g.UserInput.Get(FastMotion, false);
        if (fastMotion && !g.Features.Contains(FastMotionFeatureId))
        {
            throw new SwarmUserErrorException("MiniMax H3 Fast Motion Fix needs the MiniMaxH3FastMotionRerender node on the ComfyUI backend. Update the ComfyUI-TeaCache node package and restart the backend.");
        }
        if (g.UserInput.Get(DirectorUpscale, false) && !fastMotion && !(g.Features.Contains(DirectorUpscaleFeatureId) && g.Features.Contains(DirectorAudioLockFeatureId)))
        {
            throw new SwarmUserErrorException("MiniMax H3 Upscale needs ComfyUI's MiniMaxH3LatentUpscaleWithModel node and the MiniMaxH3FaceAudioLock node (ComfyUI-TeaCache) on the backend. Update ComfyUI and its node packages, then restart the backend.");
        }
        if (finish && !g.Features.Contains(DirectorFinishFeatureId))
        {
            throw new SwarmUserErrorException("The MiniMax H3 Director finishing options need the SECoursesH3DirectorFinish node on the ComfyUI backend. Update the FoleyExtension node package and restart the backend.");
        }
        if (g.UserInput.Get(SmoothFps, false) && !g.UserInput.Get(AnimeCadence, false))
        {
            if (g.UserInput.TryGet(ComfyUIBackendExtension.VideoFrameInterpolationMethod, out _) && g.UserInput.Get(ComfyUIBackendExtension.VideoFrameInterpolationMultiplier, 1) > 1)
            {
                throw new SwarmUserErrorException("MiniMax H3 Smooth FPS and SwarmUI's Frame Interpolation would both add in-between frames. Use one of them.");
            }
            // InitVideoContinuation's "Continue From Last Video Frames" (another extension: looked up by its parameter id)
            if (T2IParamTypes.TryGetType("continuefromlastvideoframes", out T2IParamType continuation, g.UserInput)
                && g.UserInput.TryGetRaw(continuation, out object continuing) && $"{continuing}".Equals("true", StringComparison.OrdinalIgnoreCase))
            {
                throw new SwarmUserErrorException("MiniMax H3 Smooth FPS changes the frame count, which Continue From Last Video Frames needs to join the videos. Turn one of them off (you can smooth the joined video afterwards).");
            }
        }
    }

    /// <summary>Upscale and fast motion seed: the Director seed, or the main seed of this image for -1.</summary>
    private static long DirectorNoiseSeed(WorkflowGenerator g)
    {
        long seed = g.UserInput.Get(DirectorSeed, DefaultDirectorSeed);
        return seed >= 0 ? seed : Math.Max(0, g.UserInput.Get(T2IParamTypes.Seed));
    }

    /// <summary>Output size of the pass: the long side from MiniMax H3 Upscale Long Side when Upscale is on, otherwise the stage-1
    /// size; aspect kept, multiples of 32 (the same formula as the ComfyUI Director preset).</summary>
    private static (int Width, int Height) DirectorTargetSize(WorkflowGenerator g, int width, int height)
    {
        static int Round32(double side) => Math.Max(32, (int)Math.Round(side / 32.0) * 32);
        if (!g.UserInput.Get(DirectorUpscale, false))
        {
            return (Round32(width), Round32(height));
        }
        int longSide = g.UserInput.Get(UpscaleLongSide, 1920);
        if (longSide < Math.Max(width, height))
        {
            throw new SwarmUserErrorException($"MiniMax H3 Upscale Long Side ({longSide}) is smaller than the video ({width}x{height}). Choose at least {Math.Max(width, height)} or turn Upscale off.");
        }
        double scale = longSide / (double)Math.Max(width, height);
        return (Round32(width * scale), Round32(height * scale));
    }

    /// <summary>The model and positive conditioning the stage-1 sampler used (SwarmKSampler / KSamplerAdvanced, or a guider of SamplerCustomAdvanced).</summary>
    private static (JArray Model, JArray Positive) StageOneModelAndPrompt(WorkflowGenerator g, JArray stageOne, JArray fallbackModel, JArray fallbackPositive)
    {
        JObject inputs = g.Workflow[$"{stageOne[0]}"]?["inputs"] as JObject;
        if (inputs?["guider"] is JArray guiderPath && g.Workflow[$"{guiderPath[0]}"]?["inputs"] is JObject guiderInputs)
        {
            inputs = guiderInputs;
        }
        JArray model = inputs?["model"] as JArray ?? fallbackModel;
        JArray positive = inputs?["positive"] as JArray ?? inputs?["conditioning"] as JArray ?? inputs?["cond1"] as JArray ?? fallbackPositive;
        if (model is null || positive is null)
        {
            throw new SwarmReadableErrorException("MiniMax H3 Director could not find the model and prompt of the first MiniMax H3 sampler.");
        }
        return (model, positive);
    }

    private static bool SamePath(JArray a, JArray b) => a is not null && b is not null && a.Count == 2 && b.Count == 2 && $"{a[0]}" == $"{b[0]}" && $"{a[1]}" == $"{b[1]}";

    private static bool IsConditioningInput(string name) => name == "positive" || name == "cond" || name.StartsWith("conditioning", StringComparison.Ordinal);

    /// <summary>The conditioning for the bigger latent. Text, reference and audio conditioning is size-free and reused; nodes that
    /// encode frames at the latent's size (first/last-frame keyframes, frame guides such as the continuation context) are created
    /// again with the new latent, and every node between them and the sampler is cloned to carry the new conditioning.</summary>
    private static JArray RemakeConditioningAtSize(WorkflowGenerator g, JArray path, JArray latent, int width, int height, Dictionary<string, string> remade, int depth = 0)
    {
        if (path is null || path.Count != 2 || depth > 48 || g.Workflow[$"{path[0]}"] is not JObject node || node["inputs"] is not JObject inputs)
        {
            return path;
        }
        string id = $"{path[0]}";
        int output = path[1].Value<int>();
        if (remade.TryGetValue(id, out string done))
        {
            return done is null ? path : WorkflowGenerator.NodePath(done, output);
        }
        string nodeClass = $"{node["class_type"]}";
        JObject newInputs = null;
        foreach (JProperty input in inputs.Properties().ToArray())
        {
            if (input.Value is not JArray link || link.Count != 2 || !IsConditioningInput(input.Name))
            {
                continue;
            }
            JArray changed = RemakeConditioningAtSize(g, link, latent, width, height, remade, depth + 1);
            if (!SamePath(changed, link))
            {
                newInputs ??= (JObject)inputs.DeepClone();
                newInputs[input.Name] = changed;
            }
        }
        if (newInputs is null && !SizeBoundConditioning.Contains(nodeClass))
        {
            remade[id] = null;
            return path;
        }
        newInputs ??= (JObject)inputs.DeepClone();
        if (newInputs["latent"] is JArray)
        {
            newInputs["latent"] = latent.DeepClone();
        }
        if (nodeClass == "MiniMaxH3ImageToVideo")
        {
            newInputs["width"] = width;
            newInputs["height"] = height;
        }
        foreach (string frameInput in new[] { "first_frame", "last_frame" })
        {
            if (newInputs[frameInput] is JArray frame)
            {
                newInputs[frameInput] = UnscaledFrame(g, frame);
            }
        }
        string created = g.CreateNode(nodeClass, newInputs);
        remade[id] = created;
        return WorkflowGenerator.NodePath(created, output);
    }

    /// <summary>SwarmUI's Image To Video pass stretches the init image to the stage-1 size (ImageScale, crop disabled) before it
    /// takes frame 0. The bigger keyframe is encoded from the image before that resize, which the keyframe node stretches the same way.</summary>
    private static JToken UnscaledFrame(WorkflowGenerator g, JArray frame)
    {
        if (g.Workflow[$"{frame[0]}"] is JObject pick && $"{pick["class_type"]}" == "ImageFromBatch" && pick["inputs"] is JObject pickInputs
            && pickInputs["image"] is JArray scaledPath && g.Workflow[$"{scaledPath[0]}"] is JObject scale && $"{scale["class_type"]}" == "ImageScale"
            && $"{scale["inputs"]?["crop"]}" == "disabled" && scale["inputs"]?["image"] is JArray original)
        {
            JObject inputs = (JObject)pickInputs.DeepClone();
            inputs["image"] = original.DeepClone();
            return WorkflowGenerator.NodePath(g.CreateNode("ImageFromBatch", inputs), 0);
        }
        return frame.DeepClone();
    }

    /// <summary>The upscale pass: latent upscale, stage-1 audio locked in, then the short re-render. Returns the refined latent.</summary>
    private static JArray CreateUpscalePass(WorkflowGenerator g, JArray stageOne, JArray model, JArray positive, int width, int height)
    {
        string loader = g.CreateNode("LatentUpscaleModelLoader", new JObject()
        {
            ["model_name"] = g.UserInput.Get(UpscaleModel, DefaultLatentUpscaler)
        });
        string upscaled = g.CreateNode("MiniMaxH3LatentUpscaleWithModel", new JObject()
        {
            ["model"] = WorkflowGenerator.NodePath(loader, 0),
            ["samples"] = stageOne.DeepClone(),
            ["width"] = width,
            ["height"] = height
        });
        string locked = g.CreateNode("MiniMaxH3FaceAudioLock", new JObject()
        {
            ["av_latent"] = WorkflowGenerator.NodePath(upscaled, 0),
            ["source_latent"] = stageOne.DeepClone(),
            ["lock_audio"] = true
        });
        JArray conditioning = RemakeConditioningAtSize(g, positive, WorkflowGenerator.NodePath(locked, 0), width, height, new Dictionary<string, string>());
        string guider = g.CreateNode("BasicGuider", new JObject()
        {
            ["model"] = model.DeepClone(),
            ["conditioning"] = conditioning.DeepClone()
        });
        string noise = g.CreateNode("RandomNoise", new JObject() { ["noise_seed"] = DirectorNoiseSeed(g) });
        string sampler = g.CreateNode("KSamplerSelect", new JObject() { ["sampler_name"] = g.UserInput.Get(DirectorSampler, "lcm") });
        string sigmas = g.CreateNode("ManualSigmas", new JObject() { ["sigmas"] = g.UserInput.Get(DirectorSigmas, DirectorTailSigmas) });
        string refined = g.CreateNode("SamplerCustomAdvanced", new JObject()
        {
            ["noise"] = WorkflowGenerator.NodePath(noise, 0),
            ["guider"] = WorkflowGenerator.NodePath(guider, 0),
            ["sampler"] = WorkflowGenerator.NodePath(sampler, 0),
            ["sigmas"] = WorkflowGenerator.NodePath(sigmas, 0),
            ["latent_image"] = WorkflowGenerator.NodePath(locked, 0)
        });
        Logs.Info($"MiniMax H3 Upscale added ({width}x{height}, sampler {g.UserInput.Get(DirectorSampler, "lcm")}, sigmas '{g.UserInput.Get(DirectorSigmas, DirectorTailSigmas)}', seed {DirectorNoiseSeed(g)}, {(SamePath(conditioning, positive) ? "conditioning reused" : "frame guides encoded again at the new size")}).");
        return WorkflowGenerator.NodePath(refined, 0);
    }

    /// <summary>The fast motion pass. Returns the node id (outputs: images 0, audio 1, stage1_images 2, report 3).</summary>
    private static string CreateFastMotionPass(WorkflowGenerator g, JArray stageOne, JArray model, JArray positive, JArray vae, int width, int height)
    {
        string sampler = g.CreateNode("KSamplerSelect", new JObject() { ["sampler_name"] = g.UserInput.Get(DirectorSampler, "lcm") });
        string sigmas = g.CreateNode("ManualSigmas", new JObject() { ["sigmas"] = g.UserInput.Get(DirectorSigmas, DirectorTailSigmas) });
        string fastMotion = g.CreateNode("MiniMaxH3FastMotionRerender", new JObject()
        {
            ["model"] = model.DeepClone(),
            ["positive"] = positive.DeepClone(),
            ["samples"] = stageOne.DeepClone(),
            ["vae"] = vae.DeepClone(),
            ["audio_vae"] = g.CurrentAudioVae.Path.DeepClone(),
            ["noise_seed"] = DirectorNoiseSeed(g),
            ["width"] = width,
            ["height"] = height,
            ["sampler"] = WorkflowGenerator.NodePath(sampler, 0),
            ["sigmas"] = WorkflowGenerator.NodePath(sigmas, 0),
            ["quality"] = g.UserInput.Get(FastMotionQuality, "economy"),
            ["audio"] = g.UserInput.Get(FastMotionAudio, "blend, favour original"),
            ["profile"] = g.UserInput.Get(FastMotionProfile, "jerk")
        });
        Logs.Info($"MiniMax H3 Fast Motion Fix added ({width}x{height}{(g.UserInput.Get(DirectorUpscale, false) ? ", also does the upscale" : "")}, quality {g.UserInput.Get(FastMotionQuality, "economy")}, seed {DirectorNoiseSeed(g)}).");
        return fastMotion;
    }

    /// <summary>The soundtrack of a fast motion result: the exact init audio when there is one, else the node's own audio.</summary>
    private static WGNodeData FastMotionAudioOutput(WorkflowGenerator g, string fastMotion, T2IModelCompatClass compat)
    {
        JArray audio = WorkflowGenerator.NodePath(fastMotion, 1);
        if (InitAudioStates.TryGetValue(g, out InitAudioState initAudio) && initAudio.ConditioningNode is not null)
        {
            audio = WorkflowGenerator.NodePath(initAudio.ConditioningNode, 2);
        }
        return new WGNodeData(audio, g, WGNodeData.DT_AUDIO, compat);
    }

    private static bool DirectorAppliesToBase(WorkflowGenerator g)
    {
        return DirectorPassRequested(g) && g.IsMiniMaxH3() && g.CurrentMedia?.DataType == WGNodeData.DT_LATENT_AUDIOVIDEO
            && !g.UserInput.Get(LongLipSync, false) && g.CurrentAudioVae is not null;
    }

    /// <summary>Base MiniMax H3 generation (wraps the core decode, priority 1): put the upscale pass between the sampler and the
    /// decode, or replace the decode with the fast motion pass.</summary>
    private static void ApplyDirectorBeforeDecode(WorkflowGenerator g)
    {
        if (!DirectorAppliesToBase(g))
        {
            return;
        }
        JArray stageOne = g.CurrentMedia.Path;
        int stageWidth = g.CurrentMedia.Width ?? g.UserInput.GetImageWidth(), stageHeight = g.CurrentMedia.Height ?? g.UserInput.GetImageHeight();
        (int width, int height) = DirectorTargetSize(g, stageWidth, stageHeight);
        (JArray model, JArray positive) = StageOneModelAndPrompt(g, stageOne, g.CurrentModel?.Path, g.FinalPrompt);
        DirectorState state = DirectorStates.GetOrCreateValue(g);
        state.StageOneLatent = (JArray)stageOne.DeepClone();
        state.VideoVae = (JArray)g.CurrentVae.Path.DeepClone();
        state.BeforeFrames = null;
        if (g.UserInput.Get(FastMotion, false))
        {
            string fastMotion = CreateFastMotionPass(g, stageOne, model, positive, g.CurrentVae.Path, width, height);
            WGNodeData frames = g.CurrentMedia.WithPath(WorkflowGenerator.NodePath(fastMotion, 0), WGNodeData.DT_VIDEO);
            frames.Width = width;
            frames.Height = height;
            frames.AttachedAudio = FastMotionAudioOutput(g, fastMotion, g.CurrentMedia.Compat);
            g.CurrentMedia = frames;
            state.BeforeFrames = WorkflowGenerator.NodePath(fastMotion, 2);
            return;
        }
        JArray refined = CreateUpscalePass(g, stageOne, model, positive, width, height);
        g.CurrentMedia = g.CurrentMedia.WithPath(refined);
        g.CurrentMedia.Width = width;
        g.CurrentMedia.Height = height;
    }

    /// <summary>After the base decode: with only finishing options on, the compare video's "before" is the decoded video.</summary>
    private static void RememberDirectorBeforeFrames(WorkflowGenerator g)
    {
        if (!DirectorCompareRequested(g) || g.CurrentMedia is null || !g.CurrentMedia.IsRawMedia || g.CurrentMedia.DataType == WGNodeData.DT_AUDIO)
        {
            return;
        }
        DirectorState state = DirectorStates.GetOrCreateValue(g);
        if (state.StageOneLatent is null && state.BeforeFrames is null)
        {
            state.BeforeFrames = (JArray)g.CurrentMedia.Path.DeepClone();
        }
    }

    /// <summary>Image To Video pass with a MiniMax H3 Video Model (wraps the core step 11, which samples and decodes in one go):
    /// re-point the pass's AV split at the upscaled latent, or replace its video decode and audio with the fast motion pass.</summary>
    private static void ApplyDirectorImageToVideo(WorkflowGenerator g, HashSet<string> existing)
    {
        if (existing is null || !g.UserInput.TryGet(T2IParamTypes.VideoModel, out T2IModel videoModel) || !IsMiniMaxH3Model(videoModel)
            || g.UserInput.Get(AudioOnly, false) || g.UserInput.Get(LongLipSync, false))
        {
            return;
        }
        List<JProperty> created = [.. g.Workflow.Properties().Where(p => !existing.Contains(p.Name))];
        DirectorState state = DirectorStates.GetOrCreateValue(g);
        if (!DirectorPassRequested(g))
        {
            if (g.CurrentMedia is not null && g.CurrentMedia.IsRawMedia && g.CurrentMedia.DataType != WGNodeData.DT_AUDIO)
            {
                state.StageOneLatent = null;
                state.BeforeFrames = (JArray)g.CurrentMedia.Path.DeepClone();
            }
            return;
        }
        JObject split = created.Select(p => p.Value as JObject).LastOrDefault(node => $"{node?["class_type"]}" == "LTXVSeparateAVLatent" && node["inputs"]?["av_latent"] is JArray);
        if (split is null || g.CurrentAudioVae is null)
        {
            throw new SwarmReadableErrorException("MiniMax H3 Director could not find the sampled audio/video latent of the Image To Video pass.");
        }
        JArray stageOne = (JArray)split["inputs"]["av_latent"].DeepClone();
        string splitId = created.First(p => ReferenceEquals(p.Value, split)).Name;
        JProperty decodeProperty = created.LastOrDefault(p => $"{p.Value["class_type"]}" is "VAEDecodeTiled" or "VAEDecode"
            && p.Value["inputs"]?["samples"] is JArray samples && SamePath(samples, WorkflowGenerator.NodePath(splitId, 0)));
        JArray vae = decodeProperty?.Value["inputs"]?["vae"] as JArray ?? g.CurrentVae?.Path;
        JObject emptyLatent = created.Select(p => p.Value as JObject).LastOrDefault(node => $"{node?["class_type"]}" == "SwarmEmptyMiniMaxH3LatentAV");
        int? stageWidth = emptyLatent?["inputs"]?["width"]?.Type == JTokenType.Integer ? emptyLatent["inputs"].Value<int>("width") : g.CurrentMedia?.Width;
        int? stageHeight = emptyLatent?["inputs"]?["height"]?.Type == JTokenType.Integer ? emptyLatent["inputs"].Value<int>("height") : g.CurrentMedia?.Height;
        if (stageWidth is null || stageHeight is null || vae is null)
        {
            throw new SwarmReadableErrorException("MiniMax H3 Director could not read the size or VAE of the Image To Video pass.");
        }
        (int width, int height) = DirectorTargetSize(g, stageWidth.Value, stageHeight.Value);
        (JArray model, JArray positive) = StageOneModelAndPrompt(g, stageOne, null, null);
        state.StageOneLatent = stageOne;
        state.VideoVae = (JArray)vae.DeepClone();
        state.BeforeFrames = null;
        if (g.UserInput.Get(FastMotion, false))
        {
            if (decodeProperty is null)
            {
                throw new SwarmReadableErrorException("MiniMax H3 Fast Motion Fix could not find the video decode of the Image To Video pass.");
            }
            string fastMotion = CreateFastMotionPass(g, stageOne, model, positive, vae, width, height);
            JArray decoded = WorkflowGenerator.NodePath(decodeProperty.Name, 0);
            g.ReplaceNodeConnection(decoded, WorkflowGenerator.NodePath(fastMotion, 0));
            WGNodeData media = SamePath(g.CurrentMedia.Path, decoded) ? g.CurrentMedia.WithPath(WorkflowGenerator.NodePath(fastMotion, 0)) : g.CurrentMedia.Duplicate();
            media.AttachedAudio = FastMotionAudioOutput(g, fastMotion, g.CurrentMedia.Compat);
            media.Width = width;
            media.Height = height;
            g.CurrentMedia = media;
            state.BeforeFrames = WorkflowGenerator.NodePath(fastMotion, 2);
            return;
        }
        JArray refined = CreateUpscalePass(g, stageOne, model, positive, width, height);
        split["inputs"]["av_latent"] = refined;
        g.CurrentMedia.Width = width;
        g.CurrentMedia.Height = height;
    }

    /// <summary>Finishing options on the final frames (60: after the mouth pass and SwarmUI's trim / frame interpolation, before the
    /// final save at 100, which saves the finished frames at the finished frame rate).</summary>
    private static void ApplyDirectorFinish(WorkflowGenerator g)
    {
        if (!DirectorFinishRequested(g) || g.UserInput.Get(AudioOnly, false) || g.UserInput.Get(LongLipSync, false) || !H3VideoModelSelected(g))
        {
            return;
        }
        if (g.CurrentMedia is null || !g.CurrentMedia.IsRawMedia || g.CurrentMedia.DataType == WGNodeData.DT_AUDIO)
        {
            throw new SwarmReadableErrorException($"The MiniMax H3 Director finishing options expected decoded video frames but received {g.CurrentMedia?.DataType}.");
        }
        bool rtx = g.UserInput.Get(RtxUpscale, false), cadence = g.UserInput.Get(AnimeCadence, false), smooth = g.UserInput.Get(SmoothFps, false);
        bool saveFrames = g.UserInput.Get(SaveFirstLastFrames, false), savePrompt = g.UserInput.Get(SavePromptText, false), compare = g.UserInput.Get(SaveCompare, false);
        WGNodeData before = g.CurrentMedia;
        // the node's fps input is a FLOAT: MiniMax H3 renders at 24 FPS, SwarmUI's frame interpolation multiplies a plain number
        JToken fps = before.FPS is JValue fpsValue && fpsValue.Type is JTokenType.Integer or JTokenType.Float ? fpsValue.DeepClone() : new JValue(24.0);
        JObject inputs = new()
        {
            ["images"] = before.Path.DeepClone(),
            ["fps"] = fps.DeepClone(),
            ["rtx_upscale"] = rtx,
            ["rtx_scale"] = g.UserInput.Get(RtxScale, 1.5),
            ["rtx_quality"] = g.UserInput.Get(RtxQuality, "ULTRA"),
            ["anime_cadence"] = cadence,
            ["cadence_mode"] = g.UserInput.Get(CadenceMode, "auto"),
            ["cadence_pick"] = g.UserInput.Get(CadencePick, "sharpest"),
            ["smooth_fps"] = smooth,
            ["target_fps"] = g.UserInput.Get(SmoothFpsTarget, 60.0),
            ["save_first_last_frames"] = saveFrames,
            ["save_prompt_txt"] = savePrompt,
            ["filename_prefix"] = DirectorFilePrefix
        };
        if (savePrompt)
        {
            inputs["prompt"] = g.UserInput.Get(T2IParamTypes.Prompt, "");
        }
        string finish = g.CreateNode("SECoursesH3DirectorFinish", inputs);
        WGNodeData finished = before.WithPath(WorkflowGenerator.NodePath(finish, 0));
        if (rtx && before.Width is int width && before.Height is int height)
        {
            double scale = g.UserInput.Get(RtxScale, 1.5);
            finished.Width = (int)Math.Round(width * scale);
            finished.Height = (int)Math.Round(height * scale);
        }
        if (smooth && !cadence)
        {
            finished.FPS = WorkflowGenerator.NodePath(finish, 1);
            finished.Frames = null;
        }
        g.CurrentMedia = finished;
        if (compare)
        {
            JArray beforeFrames = DirectorCompareBefore(g, before);
            // compare at the source frame rate: after Smooth FPS or Anime Cadence the frames are compared before that step
            JArray after = smooth || cadence ? before.Path : WorkflowGenerator.NodePath(finish, 0);
            string compared = g.CreateNode("SECoursesCompareVideo", new JObject()
            {
                ["before"] = beforeFrames.DeepClone(),
                ["after"] = after.DeepClone(),
                ["mode"] = g.UserInput.Get(CompareMode, "side by side"),
                ["before_label"] = "Before",
                ["after_label"] = "After"
            });
            WGNodeData compareVideo = before.WithPath(WorkflowGenerator.NodePath(compared, 0), WGNodeData.DT_VIDEO);
            compareVideo.FPS = fps.DeepClone();
            compareVideo.SaveOutput(g.CurrentVae, g.CurrentAudioVae);
        }
        Logs.Info($"MiniMax H3 Director finishing added (RTX upscale {rtx}, anime cadence {cadence}, smooth FPS {(smooth ? g.UserInput.Get(SmoothFpsTarget, 60.0).ToString(CultureInfo.InvariantCulture) : "off")}, first/last frames {saveFrames}, prompt text {savePrompt}, compare {compare}).");
    }

    /// <summary>"Before" frames of the compare video: the stage-1 frames of the fast motion pass, the decoded stage-1 latent of the
    /// upscale pass, or the decoded video before the finishing options.</summary>
    private static JArray DirectorCompareBefore(WorkflowGenerator g, WGNodeData beforeFinish)
    {
        if (!DirectorStates.TryGetValue(g, out DirectorState state))
        {
            return beforeFinish.Path;
        }
        if (state.BeforeFrames is not null)
        {
            return state.BeforeFrames;
        }
        if (state.StageOneLatent is not null && state.VideoVae is not null)
        {
            string split = g.CreateNode("LTXVSeparateAVLatent", new JObject() { ["av_latent"] = state.StageOneLatent.DeepClone() });
            string decoded = g.CreateNode("VAEDecodeTiled", new JObject()
            {
                ["vae"] = state.VideoVae.DeepClone(),
                ["samples"] = WorkflowGenerator.NodePath(split, 0),
                ["tile_size"] = 256,
                ["overlap"] = 64,
                ["temporal_size"] = 9999,
                ["temporal_overlap"] = 8
            });
            return WorkflowGenerator.NodePath(decoded, 0);
        }
        return beforeFinish.Path;
    }
}
