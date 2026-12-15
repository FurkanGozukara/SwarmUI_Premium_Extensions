using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using FreneticUtilities.FreneticExtensions;
using Newtonsoft.Json.Linq;
using SwarmUI.Builtin_ComfyUIBackend;
using SwarmUI.Media;
using SwarmUI.Text2Image;
using SwarmUI.Utils;

namespace FurkanGozukara.SwarmExtensions.MiniMaxH3References;

/// <summary>"MiniMax H3 Use Tela Engine": render a MiniMax H3 generation on the Tela C++/CUDA engine (SECoursesAudioTools'
/// SECoursesTelaH3 node) instead of ComfyUI's PyTorch sampler and decoder.
///
/// SwarmUI and the other steps of this extension first build their normal ComfyUI graph. A late step then reads every MiniMax H3
/// sampler of that graph (model chain, prompt and reference conditioning, init image, init audio, latent size and length, seed,
/// steps, scheduler, CFG, shifts and LoRAs), builds one SECoursesTelaH3 node from those exact values, points every consumer of
/// the sampler's decoded frames and audio (saves, mouth pass, frame interpolation, init audio soundtrack swap) at the Tela
/// outputs, and removes the now unused native sampler, decoders, encoders and model loaders from the graph, so ComfyUI loads
/// no MiniMax H3 model. Anything the late step does not recognise keeps the native ComfyUI path for the whole generation,
/// with the reason in the server log and in the image metadata; features Tela cannot reproduce are refused up front.</summary>
public partial class MiniMaxH3ReferencesExtension
{
    private static T2IRegisteredParam<bool> TelaEnabled, TelaSpark;
    private static T2IRegisteredParam<string> TelaAfterRender;

    /// <summary>Feature id advertised when the ComfyUI backend has SECoursesTelaH3 (FurkanGozukara/SECoursesAudioTools).</summary>
    public const string TelaFeatureId = "secourses_h3_tela";

    /// <summary>Metadata key recording which engine rendered the MiniMax H3 generation and with which settings.</summary>
    public const string TelaMetadataKey = "minimax_h3_engine";

    private static readonly string[] TelaAfterRenderValues = ["keep warm", "free VRAM", "stop server"];

    private static void RegisterTelaParameters()
    {
        ComfyUIBackendExtension.NodeToFeatureMap["SECoursesTelaH3"] = TelaFeatureId;
        // Directly below the other MiniMax H3 engine options at the bottom of Core Parameters (Low VRAM 20, Video Decoder 20.2).
        TelaEnabled = T2IParamTypes.Register<bool>(new("MiniMax H3 Use Tela Engine",
            "Render this MiniMax H3 generation on the Tela C++/CUDA engine instead of ComfyUI's PyTorch path. ComfyUI then loads no MiniMax H3 model: Tela keeps its own server warm on the GPU, so the next generation with the same model, LoRAs and schedule starts at once.\n"
            + "Works with text to video, Image To Video (the init image is the first frame, an end image the last frame), MiniMax H3 References (images, videos and audio files), Init Audio lip sync, Audio Only and MiniMax H3 Image. FastH3 Omni checkpoints stay on ComfyUI. The mouth pass, frame interpolation and saving run on Tela's frames as usual.\n"
            + "Needs the Qwen3-VL INT8 ConvRot text encoder (qwen3vl_32b_minimax_h3_int8_convrot) from the MiniMax H3 bundle of the model downloader; the video VAE is the INT8 ConvRot one the ComfyUI path uses (the FP16 video VAE is optional). Tela installs itself on first use (about 500 to 630 MB, once), in the build that matches your NVIDIA driver (CUDA 13 or CUDA 12.8); it brings its own CUDA files, so the CUDA version installed on the PC does not matter.\n"
            + "Off (default) keeps the normal ComfyUI path.",
            "false", IgnoreIf: "false", FeatureFlag: TelaFeatureId, Group: T2IParamTypes.GroupCore, OrderPriority: 20.3, ChangeWeight: 2));
        TelaSpark = T2IParamTypes.Register<bool>(new("MiniMax H3 Tela Spark",
            "Tela's Spark sparse attention: faster renders with the same identity and lip sync in our tests (on an RTX A6000 at 832x1248 and 4 steps, 20 s per second of video against 32 s dense and 44 s on the ComfyUI path). Off renders every attention block (dense).",
            "true", IgnoreIf: "true", FeatureFlag: TelaFeatureId, Group: T2IParamTypes.GroupCore, OrderPriority: 20.4, DependNonDefault: TelaEnabled.Type.ID));
        TelaAfterRender = T2IParamTypes.Register<string>(new("MiniMax H3 Tela After Render",
            "What the Tela server does after a render. Keep warm (default): the next Tela generation starts at once; the server keeps the model on the GPU (about 21 GB) until ComfyUI's models are unloaded. Free VRAM: releases most of it and reloads in under a second. Stop server: frees everything; the next generation starts the server again.",
            TelaAfterRenderValues[0], IgnoreIf: TelaAfterRenderValues[0], GetValues: _ => [.. TelaAfterRenderValues], IsAdvanced: true,
            FeatureFlag: TelaFeatureId, Group: T2IParamTypes.GroupCore, OrderPriority: 20.5, DependNonDefault: TelaEnabled.Type.ID));
    }

    /// <summary>True when the base model or the Image To Video model is a MiniMax H3 (video or image) model.</summary>
    private static bool TelaModelSelected(WorkflowGenerator g)
    {
        static bool IsH3(T2IModel model) => IsMiniMaxH3Model(model) || model?.ModelClass?.CompatClass?.ID == T2IModelClassSorter.CompatMiniMaxH3Image.ID;
        return IsH3(g.UserInput.Get(T2IParamTypes.Model, null))
            || (g.UserInput.TryGet(T2IParamTypes.VideoModel, out T2IModel videoModel) && IsMiniMaxH3Model(videoModel));
    }

    /// <summary>Early (-7.95, before the reference workflow): refuse the features Tela cannot render, before any graph is built.</summary>
    private static void CheckTelaRequest(WorkflowGenerator g)
    {
        if (!g.UserInput.Get(TelaEnabled, false) || !TelaModelSelected(g))
        {
            return;
        }
        if (!g.Features.Contains(TelaFeatureId))
        {
            throw new SwarmUserErrorException("MiniMax H3 Use Tela Engine needs the Tela node (SECoursesTelaH3) of SECoursesAudioTools on the ComfyUI backend. Run Windows_Install_or_Update_SwarmUI.bat and restart SwarmUI, or turn the parameter off.");
        }
        string reason = null;
        if (g.UserInput.Get(GenjutsuEnabled, false))
        {
            reason = "MiniMax H3 Genjutsu (its SAM 3.1 guide, task LoRAs and masked composite run inside ComfyUI's sampler)";
        }
        else if (g.UserInput.Get(RefModBuilder, false) || ActiveRefMods(g).Length > 0)
        {
            reason = "MiniMax H3 RefMods (Tela has no RefMod input)";
        }
        else if (g.UserInput.Get(LongLipSync, false))
        {
            reason = "MiniMax H3 Long Lip Sync. Turn Long Lip Sync off: with Init Audio Match Duration Tela renders the whole init audio in one generation and splits it into windows by itself only when the GPU needs it";
        }
        else if (g.UserInput.Get(FaceInpaint, false) && !g.UserInput.Get(AudioOnly, false))
        {
            reason = "Video Face Inpainting (its second pass needs ComfyUI's sampled latent and model)";
        }
        if (reason is not null)
        {
            throw new SwarmUserErrorException($"MiniMax H3 Use Tela Engine cannot render {reason}. Turn one of them off.");
        }
    }

    /// <summary>Audio Only ends the workflow at its FLAC save (9.9), so the Tela route runs right before it.</summary>
    private static void ApplyTelaEngineAudioOnly(WorkflowGenerator g)
    {
        if (g.UserInput.Get(AudioOnly, false))
        {
            ApplyTelaEngine(g);
        }
    }

    /// <summary>After the core's final save (100) and cleanup (200): every consumer of the native output exists by now.</summary>
    private static void ApplyTelaEngineFinal(WorkflowGenerator g)
    {
        if (!g.UserInput.Get(AudioOnly, false))
        {
            ApplyTelaEngine(g);
        }
    }

    /// <summary>A native path the Tela route does not recognise: the whole generation keeps ComfyUI.</summary>
    private sealed class TelaNativeKept(string reason) : Exception(reason)
    {
    }

    /// <summary>Everything one native MiniMax H3 sampler receives, plus the nodes that consume its output.</summary>
    private sealed class TelaPlan
    {
        public string Sampler;
        public JToken Seed, Prompt, Width, Height, Frames;
        public int Steps;
        public double Cfg, ShiftVideo = 12, ShiftAudio = 3;
        public string SamplerName, Scheduler, Checkpoint, NegativePrompt = "";
        public bool Image;
        public JArray FirstFrame, LastFrame, ForcedAudio;
        public List<(JArray Frames, JToken Fps, JArray Audio)> RefVideos = [];
        public string RefImageSize = "match";
        public List<JArray> RefImages = [], RefAudios = [];
        public List<(string Name, double Strength)> Loras = [];
        public List<string> Notes = [];
        public List<string> VideoDecodes = [], AudioDecodes = [], InitAudioNodes = [];
        public HashSet<string> OldRoots = [];
    }

    private static readonly HashSet<string> TelaSamplerClasses = ["SwarmKSampler", "KSamplerAdvanced", "KSampler", "SamplerCustomAdvanced", "SamplerCustom"];

    /// <summary>SECoursesTelaH3's sampler choices (Tela 0.5.21), named as in ComfyUI.</summary>
    private static readonly HashSet<string> TelaSamplers = ["euler", "lcm", "res_multistep", "res_2s", "euler_ancestral", "er_sde", "dpmpp_2m", "dpmpp_2m_sde", "dpmpp_3m_sde"];

    private static JArray TelaLink(JToken token)
    {
        return token is JArray link && link.Count == 2 && link[0].Type == JTokenType.String ? link : null;
    }

    private static (string Id, JObject Node, string Class, int Port) TelaNode(WorkflowGenerator g, JToken token)
    {
        JArray link = TelaLink(token);
        if (link is null || g.Workflow[$"{link[0]}"] is not JObject node)
        {
            return (null, null, null, -1);
        }
        return ($"{link[0]}", node, $"{node["class_type"]}", link[1].Type == JTokenType.Integer ? link[1].Value<int>() : int.Parse($"{link[1]}", CultureInfo.InvariantCulture));
    }

    /// <summary>Every (node id, input name) whose input links to output <paramref name="port"/> of node <paramref name="id"/>.</summary>
    private static List<(string Id, string Class)> TelaConsumers(WorkflowGenerator g, string id, int port)
    {
        List<(string, string)> result = [];
        foreach (JProperty property in g.Workflow.Properties())
        {
            if (property.Value["inputs"] is not JObject inputs)
            {
                continue;
            }
            foreach (JProperty input in inputs.Properties())
            {
                if (TelaLink(input.Value) is JArray link && $"{link[0]}" == id && $"{link[1]}" == $"{port}")
                {
                    result.Add((property.Name, $"{property.Value["class_type"]}"));
                    break;
                }
            }
        }
        return result;
    }

    /// <summary>The model input chain of a sampler (through SamplerCustom guiders): true when it loads a MiniMax H3 model.</summary>
    private static bool TelaIsH3Sampler(WorkflowGenerator g, JObject sampler)
    {
        JToken model = sampler["inputs"]?["model"];
        if (model is null && TelaNode(g, sampler["inputs"]?["guider"]) is (_, JObject guider, _, _))
        {
            model = guider["inputs"]?["model"];
        }
        for (int hop = 0; hop < 24; hop++)
        {
            (_, JObject node, string cls, _) = TelaNode(g, model);
            if (node is null)
            {
                return false;
            }
            if (cls == "MiniMaxH3SigmaShift")
            {
                return true;
            }
            JObject inputs = node["inputs"] as JObject;
            string file = $"{inputs?["unet_name"] ?? inputs?["ckpt_name"]}";
            if (file.Length > 0)
            {
                return Regex.IsMatch(file, "h3", RegexOptions.IgnoreCase);
            }
            model = inputs?["model"];
        }
        return false;
    }

    private static void ApplyTelaEngine(WorkflowGenerator g)
    {
        if (!g.UserInput.Get(TelaEnabled, false))
        {
            return;
        }
        if (!TelaModelSelected(g))
        {
            // A value left over from an earlier preset (or sent by an API client) must not affect other models.
            Logs.Debug("MiniMax H3 Use Tela Engine is on but no MiniMax H3 model or Video Model is selected; ignoring it.");
            return;
        }
        CheckTelaRequest(g);
        List<string> samplers = [.. g.Workflow.Properties()
            .Where(p => TelaSamplerClasses.Contains($"{p.Value["class_type"]}") && TelaIsH3Sampler(g, (JObject)p.Value))
            .Select(p => p.Name)];
        if (samplers.Count == 0)
        {
            Logs.Info("MiniMax H3 Use Tela Engine: this generation has no MiniMax H3 sampler, nothing to route.");
            return;
        }
        List<TelaPlan> plans = [];
        try
        {
            if (samplers.Count > 1)
            {
                // eg Extend Video, or an H3 base pass feeding an H3 Image To Video pass: a later pass reads the earlier one's frames
                throw new TelaNativeKept($"{samplers.Count} chained MiniMax H3 sampling passes (Extend Video or two H3 passes)");
            }
            foreach (string sampler in samplers)
            {
                plans.Add(PlanTela(g, sampler));
            }
            List<string> summaries = [];
            foreach (TelaPlan plan in plans)
            {
                summaries.Add(ApplyTelaPlan(g, plan));
            }
            g.UserInput.ExtraMeta[TelaMetadataKey] = string.Join(" | ", summaries);
        }
        catch (TelaNativeKept kept)
        {
            string message = $"native ComfyUI path kept: Tela cannot reproduce {kept.Message}";
            g.UserInput.ExtraMeta[TelaMetadataKey] = message;
            Logs.Warning($"MiniMax H3 Use Tela Engine: {message}. The generation runs on ComfyUI as if the parameter were off.");
        }
    }

    /// <summary>Reads one native MiniMax H3 sampler and what it receives; throws TelaNativeKept for anything not reproducible.</summary>
    private static TelaPlan PlanTela(WorkflowGenerator g, string samplerId)
    {
        JObject sampler = (JObject)g.Workflow[samplerId];
        string samplerClass = $"{sampler["class_type"]}";
        if (samplerClass is not ("SwarmKSampler" or "KSamplerAdvanced"))
        {
            throw new TelaNativeKept($"the custom sampler node {samplerClass}");
        }
        JObject s = (JObject)sampler["inputs"];
        TelaPlan plan = new() { Sampler = samplerId };
        plan.OldRoots.Add(samplerId);
        int Int(string key) => s[key]?.Type == JTokenType.Integer ? s[key].Value<int>() : throw new TelaNativeKept($"a linked sampler {key}");
        plan.Steps = Int("steps");
        if (Int("start_at_step") > 0)
        {
            throw new TelaNativeKept("a partial denoise (Init Image Creativity or Video2Video Creativity above 0)");
        }
        if (Int("end_at_step") < plan.Steps || $"{s["return_with_leftover_noise"]}" == "enable" || $"{s["add_noise"]}" == "disable")
        {
            throw new TelaNativeKept("a split sampling run (refiner or sampler step range)");
        }
        if (samplerClass == "SwarmKSampler")
        {
            if ((s["var_seed_strength"]?.Value<double>() ?? 0) > 0)
            {
                throw new TelaNativeKept("a variation seed");
            }
            // sigma_min / sigma_max only reshape SwarmKSampler's karras and exponential schedules (the Image To Video pass always sets
            // 0.002 / 1000); those two schedulers already fall back to Tela's own schedule below
            if (TelaLink(s["model_negative"]) is not null)
            {
                throw new TelaNativeKept("a separate negative model");
            }
        }
        plan.Seed = s["noise_seed"];
        plan.Cfg = s["cfg"]?.Type is JTokenType.Float or JTokenType.Integer ? s["cfg"].Value<double>() : throw new TelaNativeKept("a linked CFG");
        plan.SamplerName = $"{s["sampler_name"]}";
        plan.Scheduler = $"{s["scheduler"]}";

        // Model: UNET loader, LoRAs, the H3 sigma shifts; ComfyUI speed / memory patches are replaced by Tela's own engine.
        JToken model = s["model"];
        bool loaded = false;
        for (int hop = 0; hop < 64 && !loaded; hop++)
        {
            (string id, JObject node, string cls, _) = TelaNode(g, model);
            if (node is null)
            {
                throw new TelaNativeKept("an unlinked model input");
            }
            JObject inputs = (JObject)node["inputs"];
            switch (cls)
            {
                case "MiniMaxH3SigmaShift":
                    plan.ShiftVideo = inputs["shift_video"]?.Value<double>() ?? 12;
                    plan.ShiftAudio = inputs["shift_audio"]?.Value<double>() ?? 3;
                    break;
                case "LoraLoaderModelOnly":
                case "LoraLoader":
                    plan.Loras.Add(($"{inputs["lora_name"]}", inputs["strength_model"]?.Value<double>() ?? 1));
                    break;
                case "MiniMaxH3SpeedOptimizer":
                    plan.Notes.Add("MiniMax H3 Optimizations replaced by Tela's engine");
                    break;
                case "MiniMaxH3LowVRAM":
                    plan.Notes.Add("MiniMax H3 Low VRAM replaced by Tela's automatic VRAM budget");
                    break;
                case "UNETLoader":
                    plan.Checkpoint = $"{inputs["unet_name"]}";
                    loaded = true;
                    continue;
                case "UnetLoaderGGUF":
                    throw new SwarmUserErrorException("MiniMax H3 Use Tela Engine reads safetensors checkpoints (INT8 ConvRot, INT4, BF16); a GGUF model cannot run on Tela. Select a safetensors MiniMax H3 model or turn the parameter off.");
                default:
                    throw new TelaNativeKept($"the model patch node {cls}");
            }
            model = inputs["model"];
        }
        if (!loaded)
        {
            throw new TelaNativeKept("the model loader chain");
        }
        // SECoursesTelaH3 lists the diffusion models whose path names H3; other names fail ComfyUI's input check.
        if (!Regex.IsMatch(plan.Checkpoint, "h3", RegexOptions.IgnoreCase))
        {
            throw new SwarmUserErrorException($"MiniMax H3 Use Tela Engine finds MiniMax H3 checkpoints by 'h3' in the file name, and '{plan.Checkpoint}' has none. Rename the file (keep it in diffusion_models) or turn the parameter off.");
        }
        // Tela 0.5.21 loads FastH3 Omni, but in blind A/B tests (2026-12-15, two seeds) it rendered it clearly below ComfyUI
        // (teeth, lip motion, skin texture) while MiniMax H3 itself stayed close; FastH3 keeps ComfyUI's quality.
        if (Regex.IsMatch(plan.Checkpoint, "fasth3", RegexOptions.IgnoreCase))
        {
            throw new TelaNativeKept($"the FastH3 Omni checkpoint {plan.Checkpoint} (Tela renders it below ComfyUI's quality)");
        }
        plan.Loras.Reverse(); // loader first, as ComfyUI applied them

        // Positive conditioning: init audio, first/last frame, then the prompt with its references.
        JToken cond = s["positive"];
        bool prompted = false;
        for (int hop = 0; hop < 16 && !prompted; hop++)
        {
            (string id, JObject node, string cls, int port) = TelaNode(g, cond);
            if (node is null)
            {
                throw new TelaNativeKept("an unlinked positive conditioning");
            }
            JObject inputs = (JObject)node["inputs"];
            switch (cls)
            {
                case "SECoursesMiniMaxH3InitAudio" when port == 0:
                    plan.ForcedAudio ??= TelaLink(inputs["init_audio"]);
                    plan.InitAudioNodes.Add(id);
                    plan.OldRoots.Add(id);
                    cond = inputs["positive"];
                    continue;
                case "SwarmMiniMaxH3AddKeyframes" when port == 0:
                    plan.FirstFrame ??= TelaLink(inputs["first_frame"]);
                    plan.LastFrame ??= TelaLink(inputs["last_frame"]);
                    cond = inputs["conditioning"];
                    continue;
                case "MiniMaxH3ReferenceToVideo" or "SECoursesH3ReferenceToVideo" when port == 0:
                    plan.Prompt = inputs["prompt"];
                    TelaReadReferences(g, plan, inputs);
                    prompted = true;
                    continue;
                case "SwarmTextEncodeAdvanced":
                    if (TelaLink(inputs["lora_hooks"]) is not null)
                    {
                        throw new TelaNativeKept("prompt-scheduled LoRAs");
                    }
                    plan.Prompt = inputs["prompt"];
                    if (TelaNode(g, inputs["minimax_refs"]) is (_, JObject refs, string refClass, _))
                    {
                        if (refClass is not ("SwarmMiniMaxH3CollectReferences" or "SwarmMiniMaxH3ImageCollectReferences"))
                        {
                            throw new TelaNativeKept($"the reference node {refClass}");
                        }
                        TelaReadReferences(g, plan, (JObject)refs["inputs"]);
                    }
                    prompted = true;
                    continue;
                case "CLIPTextEncode":
                    plan.Prompt = inputs["text"];
                    prompted = true;
                    continue;
                default:
                    throw new TelaNativeKept($"the positive conditioning node {cls}");
            }
        }
        if (!prompted || plan.Prompt is null)
        {
            throw new TelaNativeKept("the positive prompt chain");
        }
        if (plan.Cfg > 1)
        {
            (_, JObject negative, string negClass, _) = TelaNode(g, s["negative"]);
            JToken text = negClass switch
            {
                "CLIPTextEncode" => negative["inputs"]["text"],
                "SwarmTextEncodeAdvanced" => negative["inputs"]["prompt"],
                _ => null
            };
            if (text?.Type != JTokenType.String)
            {
                throw new TelaNativeKept($"the negative conditioning node {negClass}");
            }
            plan.NegativePrompt = $"{text}";
        }

        // Latent: size and length of the native empty latent (links included: Init Audio Match Duration, the H3 Image enhancer's size).
        JToken latent = s["latent_image"];
        bool sized = false;
        for (int hop = 0; hop < 16 && !sized; hop++)
        {
            (string id, JObject node, string cls, int port) = TelaNode(g, latent);
            if (node is null)
            {
                throw new TelaNativeKept("an unlinked latent");
            }
            JObject inputs = (JObject)node["inputs"];
            switch (cls)
            {
                case "SECoursesMiniMaxH3InitAudio" when port == 1:
                    plan.ForcedAudio ??= TelaLink(inputs["init_audio"]);
                    if (!plan.InitAudioNodes.Contains(id))
                    {
                        plan.InitAudioNodes.Add(id);
                    }
                    plan.OldRoots.Add(id);
                    latent = inputs["latent"];
                    continue;
                case "LTXVSeparateAVLatent" when port == 0:
                    latent = inputs["av_latent"];
                    continue;
                case "LTXVConcatAVLatent":
                    // the core's Video Audio Input: the locked soundtrack comes in as an encoded, fully masked audio latent
                    JArray audio = TelaRawAudio(g, inputs["audio_latent"]);
                    if (audio is not null)
                    {
                        plan.ForcedAudio ??= audio;
                    }
                    latent = inputs["video_latent"];
                    continue;
                case "SwarmEmptyMiniMaxH3LatentAV" or "EmptyMiniMaxH3LatentAV":
                    if (inputs["batch_size"] is JValue batch && batch.Type == JTokenType.Integer && batch.Value<int>() != 1)
                    {
                        throw new TelaNativeKept("a batch size above 1");
                    }
                    plan.Width = inputs["width"];
                    plan.Height = inputs["height"];
                    plan.Frames = inputs["length"];
                    sized = true;
                    continue;
                case "SwarmEmptyMiniMaxH3ImageLatent":
                    if (inputs["batch_size"] is JValue imageBatch && imageBatch.Type == JTokenType.Integer && imageBatch.Value<int>() != 1)
                    {
                        throw new TelaNativeKept("a batch size above 1");
                    }
                    plan.Width = inputs["width"];
                    plan.Height = inputs["height"];
                    plan.Frames = 1;
                    plan.Image = true;
                    sized = true;
                    continue;
                default:
                    throw new TelaNativeKept($"the latent node {cls} (for example an img2img init image)");
            }
        }
        if (!sized)
        {
            throw new TelaNativeKept("the latent chain");
        }
        if (plan.Frames is JValue frames && frames.Type == JTokenType.Integer && frames.Value<int>() > 3600)
        {
            throw new SwarmUserErrorException($"MiniMax H3 Use Tela Engine renders at most 3600 frames per generation; this one asks for {frames}. Lower the frame count or turn the parameter off.");
        }
        if (plan.ForcedAudio is not null && plan.RefAudios.Count > 0)
        {
            // Tela receives the locked soundtrack as one more audio file beside the references
            throw new SwarmUserErrorException("MiniMax H3 Use Tela Engine cannot tell an Init Audio soundtrack apart from @audio references in one generation. Remove the audio references (or the Init Audio), or turn the parameter off.");
        }

        // Consumers of the sampled latent: the A/V split, its video decode(s) and audio decode(s) only.
        foreach ((string id, string cls) in TelaConsumers(g, samplerId, 0))
        {
            plan.OldRoots.Add(id);
            if (cls == "LTXVSeparateAVLatent")
            {
                foreach ((string decode, string decodeClass) in TelaConsumers(g, id, 0))
                {
                    if (decodeClass is not ("VAEDecode" or "VAEDecodeTiled"))
                    {
                        throw new TelaNativeKept($"a {decodeClass} that reads the sampled video latent");
                    }
                    plan.VideoDecodes.Add(decode);
                }
                foreach ((string decode, string decodeClass) in TelaConsumers(g, id, 1))
                {
                    if (decodeClass is not ("VAEDecodeAudio" or "LTXVAudioVAEDecode"))
                    {
                        throw new TelaNativeKept($"a {decodeClass} that reads the sampled audio latent");
                    }
                    plan.AudioDecodes.Add(decode);
                }
            }
            else if (cls is "VAEDecode" or "VAEDecodeTiled")
            {
                plan.VideoDecodes.Add(id);
            }
            else
            {
                throw new TelaNativeKept($"a {cls} that reads the sampled latent");
            }
        }
        plan.OldRoots.UnionWith(plan.VideoDecodes);
        plan.OldRoots.UnionWith(plan.AudioDecodes);
        return plan;
    }

    /// <summary>The reference inputs of MiniMaxH3ReferenceToVideo or SwarmUI's MiniMax H3 reference collectors, in label order:
    /// images are &lt;Picture 1..N&gt;, videos &lt;Video 1..K&gt; (their soundtracks &lt;Audio 1..&gt;, silent videos skipped), then the
    /// audio files.</summary>
    private static void TelaReadReferences(WorkflowGenerator g, TelaPlan plan, JObject inputs)
    {
        static int Index(string name) => int.TryParse(name.AfterLast('_'), NumberStyles.Integer, CultureInfo.InvariantCulture, out int index) ? index : 0;
        List<JProperty> Group(string prefix) => [.. inputs.Properties().Where(p => p.Name.StartsWith(prefix, StringComparison.Ordinal) && TelaLink(p.Value) is not null).OrderBy(p => Index(p.Name))];
        plan.RefAudios.AddRange(Group("ref_audios.").Select(p => TelaLink(p.Value)));
        if (inputs["ref_image_size"]?.Type == JTokenType.String)
        {
            plan.RefImageSize = $"{inputs["ref_image_size"]}";
        }
        plan.RefImages.AddRange(Group("ref_images.").Select(p => TelaLink(p.Value)));
        foreach (JProperty video in Group("ref_videos."))
        {
            JArray frames = TelaLink(video.Value);
            (_, JObject source, string sourceClass, _) = TelaNode(g, frames);
            JToken fps = sourceClass switch
            {
                "SwarmVideoResampleFPS" => source["inputs"]["fps_out"],
                "SECoursesLoadVideoB64AtSize" => source["inputs"]["fps"],
                _ => 24.0
            };
            // ref_video_audio_N is the soundtrack of ref_video_N
            plan.RefVideos.Add((frames, fps, TelaLink(inputs[$"ref_video_audios.ref_video_audio_{video.Name.AfterLast('_')}"])));
        }
    }

    /// <summary>The size ComfyUI encodes each prompt image reference at, as Tela 'WxH' reference sizes (null when unknown):
    /// MiniMaxH3ReferenceToVideo's match/max rule for the video models, the 1024-2048 short edge of MiniMax H3 Image.
    /// Python's round() rounds halves to even, as here.</summary>
    private static List<string> TelaReferenceSizes(WorkflowGenerator g, TelaPlan plan)
    {
        List<Image> images = g.UserInput.Get(T2IParamTypes.PromptImages, new List<Image>());
        if (images.Count != plan.RefImages.Count || images.Count == 0)
        {
            return null;
        }
        bool imageModel = plan.Image && Regex.IsMatch(plan.Checkpoint.Replace('\\', '/').AfterLast('/'), "image", RegexOptions.IgnoreCase)
            && !Regex.IsMatch(plan.Checkpoint, "ref2va", RegexOptions.IgnoreCase);
        if (!imageModel && (plan.Width is not JValue { Type: JTokenType.Integer } || plan.Height is not JValue { Type: JTokenType.Integer }))
        {
            return null;
        }
        static int Snap(double value) => Math.Max(32, (int)Math.Round(value / 32, MidpointRounding.ToEven) * 32);
        List<string> sizes = [];
        foreach (Image image in images)
        {
            (int w, int h) = image.GetResolution();
            if (w <= 0 || h <= 0)
            {
                return null;
            }
            double scale;
            if (imageModel)
            {
                int shortEdge = Math.Min(w, h);
                scale = Math.Min(Math.Max(shortEdge, 1024), 2048) / (double)shortEdge;
            }
            else if (plan.RefImageSize == "max")
            {
                scale = Math.Min(1.0, 2048.0 / Math.Min(w, h));
            }
            else
            {
                scale = Math.Min(1.0, Math.Sqrt(plan.Width.Value<double>() * plan.Height.Value<double>() / ((double)w * h)));
            }
            sizes.Add($"{Snap(w * scale)}x{Snap(h * scale)}");
        }
        return sizes;
    }

    /// <summary>The raw soundtrack behind an encoded, noise-masked audio latent (the core's Video Audio Input), or null when the audio
    /// latent is generated (no locked soundtrack).</summary>
    private static JArray TelaRawAudio(WorkflowGenerator g, JToken audioLatent)
    {
        JToken token = audioLatent;
        for (int hop = 0; hop < 8; hop++)
        {
            (_, JObject node, string cls, int port) = TelaNode(g, token);
            if (node is null)
            {
                return null;
            }
            JObject inputs = (JObject)node["inputs"];
            switch (cls)
            {
                case "SetLatentNoiseMask":
                    token = inputs["samples"];
                    continue;
                case "VAEEncodeAudio":
                    token = inputs["audio"];
                    continue;
                case "SwarmEnsureAudio":
                    // only pads very short audio to 0.1 s; Tela gets the loaded soundtrack itself
                    return TelaLink(inputs["audio"]);
                case "SwarmLoadAudioB64":
                    return TelaLink(token);
                case "LTXVSeparateAVLatent" when port == 1:
                case "LTXVEmptyLatentAudio":
                    return null;
                default:
                    throw new TelaNativeKept($"the audio latent node {cls}");
            }
        }
        throw new TelaNativeKept("the audio latent chain");
    }

    /// <summary>Builds the SECoursesTelaH3 node for one plan, moves every consumer of the native output onto it and removes the
    /// native sampler subgraph that nothing needs any more. Returns the metadata summary.</summary>
    private static string ApplyTelaPlan(WorkflowGenerator g, TelaPlan plan)
    {
        // restored when the native sampler cannot be detached, so the generation then runs exactly as with the switch off
        JObject snapshot = (JObject)g.Workflow.DeepClone();
        int lastId = g.LastID;
        WGNodeData media = g.CurrentMedia;
        bool spark = g.UserInput.Get(TelaSpark, true);
        // Tela 0.5's samplers by their ComfyUI names; a GPU-seeded variant renders as its sampler
        string sampler = plan.SamplerName.EndsWith("_gpu", StringComparison.Ordinal) ? plan.SamplerName[..^4] : plan.SamplerName;
        if (!TelaSamplers.Contains(sampler))
        {
            sampler = "euler";
        }
        if (sampler != plan.SamplerName)
        {
            plan.Notes.Add($"sampler {plan.SamplerName} rendered as Tela euler");
        }
        string knots = "";
        if (plan.Image)
        {
            plan.Notes.Add("Tela's MiniMax H3 Image schedule");
        }
        else if (TelaSchedule.Sigmas(plan.Scheduler, plan.Steps, plan.ShiftVideo) is double[] sigmas)
        {
            knots = TelaSchedule.Knots(sigmas);
        }
        else
        {
            plan.Notes.Add($"scheduler {plan.Scheduler} not reproducible on Tela, Tela's default schedule used (steps ignored)");
        }
        string shift = $"{plan.ShiftVideo.ToString("0.###", CultureInfo.InvariantCulture)}/{plan.ShiftAudio.ToString("0.###", CultureInfo.InvariantCulture)}";
        string loraLines = string.Join("\n", plan.Loras.Where(l => l.Strength != 0)
            .Select(l => $"{l.Name.Replace('\\', '/').AfterLast('/')}:{l.Strength.ToString("0.####", CultureInfo.InvariantCulture)}"));
        // References in the native label order: <Picture 1..N>, <Video 1..K> (their soundtracks first among <Audio j>), then the audio files.
        string references = null;
        void AddReference(string kind, JArray value, string size)
        {
            JObject refInputs = new() { [kind] = value, ["size"] = size ?? "" };
            if (references is not null)
            {
                refInputs["previous"] = WorkflowGenerator.NodePath(references, 0);
            }
            references = g.CreateNode("SECoursesTelaH3Reference", refInputs);
        }
        List<string> sizes = TelaReferenceSizes(g, plan);
        for (int i = 0; i < plan.RefImages.Count; i++)
        {
            AddReference("image", plan.RefImages[i], sizes?[i]);
        }
        JArray guideVideo = null;
        foreach ((JArray frames, JToken fps, JArray soundtrack) in plan.RefVideos)
        {
            // each reference video's prepared frames (trimmed, resampled, sized like the native path) and soundtrack as a VIDEO
            JObject videoInputs = new() { ["images"] = frames, ["fps"] = fps ?? 24.0 };
            if (soundtrack is not null)
            {
                videoInputs["audio"] = soundtrack;
            }
            JArray video = WorkflowGenerator.NodePath(g.CreateNode("CreateVideo", videoInputs), 0);
            if (plan.ForcedAudio is not null && plan.RefVideos.Count == 1)
            {
                // as SECoursesTelaH3's guide video, the locked soundtrack is named to Tela explicitly instead of the video's own;
                // with several videos SECoursesTelaH3 gives it to Tela as one more audio file
                guideVideo = video;
            }
            else
            {
                AddReference("video", video, "");
            }
        }
        foreach (JArray audio in plan.RefAudios)
        {
            AddReference("audio", audio, "");
        }
        double cfg = Math.Max(1.0, plan.Cfg);
        JObject inputs = new()
        {
            ["prompt"] = plan.Prompt.DeepClone(),
            ["width"] = plan.Width.DeepClone(),
            ["height"] = plan.Height.DeepClone(),
            ["frames"] = plan.Frames.DeepClone(),
            ["seed"] = plan.Seed.DeepClone(),
            ["spark"] = spark,
            // the same checkpoint, LoRAs and shifts whether Tela picks its FL2VA or its Ref2VA slot
            ["checkpoint"] = plan.Checkpoint,
            ["ref2va_checkpoint"] = plan.Checkpoint,
            ["speed_lora"] = "None",
            ["ref2va_speed_lora"] = "None",
            ["speed_lora_strength"] = 1.0,
            ["extra_loras"] = loraLines,
            ["sampler"] = sampler,
            ["sigmas"] = knots,
            ["ref2va_sigmas"] = knots,
            ["shift"] = shift,
            ["ref2va_shift"] = shift,
            ["cfg"] = cfg,
            ["audio_mode"] = plan.ForcedAudio is not null ? "forced" : "generate",
            ["after_render"] = g.UserInput.Get(TelaAfterRender, TelaAfterRenderValues[0]),
            ["decode_frames"] = !plan.Image,
            // SwarmMiniMaxH3AddKeyframes stretches the first and the last frame to the canvas (Video End Image arrives at its
            // own size); the node otherwise fits them like ComfyUI's MiniMaxH3ImageToVideo (last frame cover-cropped)
            ["keyframe_fit"] = "swarmui"
            // quant, lora_mode, vram_budget (VRAM measured after ComfyUI unloads its models) and the window options keep the
            // node's defaults, so a renamed choice there never fails ComfyUI's input check
        };
        if (cfg > 1 && !string.IsNullOrWhiteSpace(plan.NegativePrompt))
        {
            inputs["negative_prompt"] = plan.NegativePrompt;
        }
        if (plan.FirstFrame is not null)
        {
            inputs["first_frame"] = plan.FirstFrame;
        }
        if (plan.LastFrame is not null)
        {
            inputs["last_frame"] = plan.LastFrame;
        }
        if (plan.ForcedAudio is not null)
        {
            inputs["audio"] = plan.ForcedAudio;
        }
        if (references is not null)
        {
            inputs["tela_refs"] = WorkflowGenerator.NodePath(references, 0);
        }
        if (guideVideo is not null)
        {
            inputs["guide_video"] = guideVideo;
        }
        string tela = g.CreateNode("SECoursesTelaH3", inputs);

        // Every consumer of the native output now reads Tela's: frames (1), audio (2), and the init audio soundtrack swap.
        Dictionary<string, JArray> moved = [];
        foreach (string decode in plan.VideoDecodes)
        {
            moved[$"{decode}:0"] = WorkflowGenerator.NodePath(tela, 1);
        }
        foreach (string decode in plan.AudioDecodes)
        {
            moved[$"{decode}:0"] = WorkflowGenerator.NodePath(tela, 2);
        }
        foreach (string initAudio in plan.InitAudioNodes)
        {
            moved[$"{initAudio}:2"] = WorkflowGenerator.NodePath(tela, 2);
        }
        foreach ((string from, JArray to) in moved)
        {
            g.ReplaceNodeConnection([from.BeforeLast(':'), int.Parse(from.AfterLast(':'), CultureInfo.InvariantCulture)], to);
        }
        // SwarmUI's current media can still point into the native nodes: after a joint audio/video decode the decoded frames keep
        // the *latent* audio of the A/V split as AttachedAudio (WGNodeData.DecodeLatents), which would hold the sampler in the graph.
        WGNodeData RemapMedia(WGNodeData data, bool audio)
        {
            if (data?.Path is not JArray path)
            {
                return data;
            }
            if (moved.TryGetValue($"{path[0]}:{path[1]}", out JArray target))
            {
                return data.WithPath(target);
            }
            if (!plan.OldRoots.Contains($"{path[0]}"))
            {
                return data;
            }
            bool isAudio = audio || data.DataType == WGNodeData.DT_AUDIO || data.DataType == WGNodeData.DT_LATENT_AUDIO;
            return isAudio ? data.WithPath(WorkflowGenerator.NodePath(tela, 2), WGNodeData.DT_AUDIO)
                : data.WithPath(WorkflowGenerator.NodePath(tela, 1), plan.Image ? WGNodeData.DT_IMAGE : WGNodeData.DT_VIDEO);
        }
        if (g.CurrentMedia is not null)
        {
            g.CurrentMedia = RemapMedia(g.CurrentMedia, false);
            if (g.CurrentMedia.AttachedAudio is not null)
            {
                g.CurrentMedia.AttachedAudio = RemapMedia(g.CurrentMedia.AttachedAudio, true);
            }
        }

        // Remove the native subgraph nothing reads any more (sampler, decoders, text/reference encoders, model loaders), so
        // ComfyUI neither runs nor loads them. Outputs, the Tela node and the current media keep everything they need.
        List<string> keepRoots = [.. g.Workflow.Properties().Where(p => TelaIsOutput($"{p.Value["class_type"]}")).Select(p => p.Name), tela];
        if (g.CurrentMedia?.Path is JArray currentPath)
        {
            keepRoots.Add($"{currentPath[0]}");
        }
        if (g.CurrentMedia?.AttachedAudio?.Path is JArray attachedPath)
        {
            keepRoots.Add($"{attachedPath[0]}");
        }
        HashSet<string> keep = TelaUpstream(g, keepRoots);
        if (keep.Contains(plan.Sampler))
        {
            // something not recognised still reads the native sampler: put the untouched native graph back and run it on ComfyUI
            List<string> holders = [.. keepRoots.Where(root => TelaUpstream(g, [root]).Contains(plan.Sampler)).Select(root => $"{root} ({g.Workflow[root]?["class_type"]})")];
            List<string> readers = [.. g.Workflow.Properties().Where(p => !plan.OldRoots.Contains(p.Name) && p.Value["inputs"] is JObject i
                && i.Properties().Any(input => TelaLink(input.Value) is JArray l && plan.OldRoots.Contains($"{l[0]}"))).Select(p => $"{p.Name} ({p.Value["class_type"]})")];
            g.Workflow = snapshot;
            g.LastID = lastId;
            g.CurrentMedia = media;
            foreach (string key in g.NodeHelpers.Where(h => !g.Workflow.ContainsKey(h.Value)).Select(h => h.Key).ToArray())
            {
                g.NodeHelpers.Remove(key); // node reuse lookups of the discarded Tela nodes
            }
            throw new TelaNativeKept($"a workflow part that still reads the native sampler (kept by {string.Join(", ", holders)}; native readers {string.Join(", ", readers)})");
        }
        HashSet<string> native = TelaUpstream(g, plan.OldRoots);
        int removed = 0;
        foreach (string id in native.Where(id => !keep.Contains(id)).ToArray())
        {
            g.Workflow.Remove(id);
            removed++;
        }
        // Leftovers no output reads that pointed into the removed nodes (eg the core's unused SwarmMiniMaxH3CollectReferences
        // once MiniMax H3 References replaced its encoder) would now hold dangling links: drop them too.
        bool dropped = true;
        while (dropped)
        {
            dropped = false;
            foreach (JProperty node in g.Workflow.Properties().Where(p => !keep.Contains(p.Name)).ToArray())
            {
                if (node.Value["inputs"] is JObject nodeInputs && nodeInputs.Properties().Any(i => TelaLink(i.Value) is JArray l && !g.Workflow.ContainsKey($"{l[0]}")))
                {
                    g.Workflow.Remove(node.Name);
                    removed++;
                    dropped = true;
                }
            }
        }
        List<string> loadersLeft = [.. keep.Where(id => g.Workflow[id] is JObject node && Regex.IsMatch($"{node["class_type"]}", "Loader", RegexOptions.IgnoreCase)
            && !$"{node["class_type"]}".StartsWith("SwarmLoad", StringComparison.Ordinal)).Select(id => $"{g.Workflow[id]["class_type"]}")];

        string summary = $"Tela {(spark ? "Spark" : "dense")} | {plan.Checkpoint.Replace('\\', '/').AfterLast('/')} | {(plan.Image ? "image" : "video")} "
            + $"| {sampler}, {(knots.Length > 0 ? $"{plan.Steps} steps {plan.Scheduler} ({knots})" : "Tela schedule")}, shift {shift}, CFG {cfg.ToString("0.##", CultureInfo.InvariantCulture)} "
            + $"| LoRAs: {(loraLines.Length > 0 ? loraLines.Replace("\n", ", ") : "none")} "
            + $"| {(plan.FirstFrame is not null ? "first frame, " : "")}{(plan.LastFrame is not null ? "last frame, " : "")}{plan.RefImages.Count} image ref(s){(sizes is not null ? $" ({string.Join(", ", sizes)})" : "")}, {plan.RefVideos.Count} video ref(s), {plan.RefAudios.Count} audio ref(s), audio {(plan.ForcedAudio is not null ? "forced" : "generated")}"
            + (plan.Notes.Count > 0 ? $" | notes: {string.Join("; ", plan.Notes)}" : "");
        Logs.Info($"MiniMax H3 Use Tela Engine: native sampler {plan.Sampler} replaced by SECoursesTelaH3 node {tela}; {removed} native node(s) removed{(loadersLeft.Count > 0 ? $"; loaders still used by other parts of the workflow: {string.Join(", ", loadersLeft)}" : "")}. {summary}");
        return summary;
    }

    /// <summary>Node classes ComfyUI runs as outputs (SwarmUI's save, preview and metadata nodes, ComfyUI's Save*/Preview*).</summary>
    private static bool TelaIsOutput(string cls)
    {
        return cls.Contains("Save", StringComparison.Ordinal) || cls.Contains("Preview", StringComparison.Ordinal);
    }

    /// <summary>The given nodes and every node they read from.</summary>
    private static HashSet<string> TelaUpstream(WorkflowGenerator g, IEnumerable<string> roots)
    {
        HashSet<string> seen = [];
        Stack<string> pending = new(roots);
        while (pending.Count > 0)
        {
            string id = pending.Pop();
            if (!seen.Add(id) || g.Workflow[id]?["inputs"] is not JObject inputs)
            {
                continue;
            }
            foreach (JProperty input in inputs.Properties())
            {
                if (TelaLink(input.Value) is JArray link && g.Workflow.ContainsKey($"{link[0]}"))
                {
                    pending.Push($"{link[0]}");
                }
            }
        }
        return seen;
    }
}
