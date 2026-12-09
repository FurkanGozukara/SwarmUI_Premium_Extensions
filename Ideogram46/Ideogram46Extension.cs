using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SwarmUI.Builtin_ComfyUIBackend;
using SwarmUI.Core;
using SwarmUI.Media;
using SwarmUI.Text2Image;
using SwarmUI.Utils;

namespace FurkanGozukara.SwarmExtensions.Ideogram46;

/// <summary>Ideogram 4.6 on SwarmUI's native Ideogram 4 workflow until SwarmUI supports 4.6 itself: the official magic prompt,
/// prompt images as reference latents, the 4.6 sigma schedule and the snapback, through the SECoursesAudioTools Ideogram 4.6
/// nodes (ideogram46_nodes.py).</summary>
public class Ideogram46Extension : Extension
{
    private const string Feature = "secourses_ideogram46";
    private const string InputError = "secourses_ideogram46_input_error";
    private const string TextEncoder = "qwen3vl_8b_int8_convrot.safetensors";
    private const string MagicLora = "qwen3vl_8b_ideogram_4.6_magic_prompt_lora_bf16.safetensors";
    private const string EncodeHelper = "ideogram46_encode", Image1Helper = "ideogram46_image1";
    // The labels of MAGIC_MODES, SIZE_MODES and REFERENCE_MODES in ideogram46_nodes.py, which validates them again.
    private static readonly List<string> MagicModes = ["On: the magic prompt writes the caption (official)", "Off: use my prompt or JSON caption exactly"];
    private static readonly List<string> SizeModes = ["Auto: edits keep image 1's shape at the size below", "Original: edits keep image 1's own size (official, up to 16.7 MP)", "Exact: always the width and height below"];
    private static readonly List<string> ReferenceModes = ["Original size (official, best detail)", "Match the result size (faster for big photos)"];
    private static readonly List<T2IParamType> OwnParams = [];
    private static T2IRegisteredParam<bool> Enabled, Snapback, ShadeMatch;
    private static T2IRegisteredParam<string> Magic, EditSize, ReferenceSize, PromptList;
    private static T2IRegisteredParam<double> Threshold, Blur, Feather;
    private static T2IRegisteredParam<int> MaxLength;
    private static readonly Regex ReferenceAlias = new(@"(?<![\w@])@(?:image|img|picture|pic)(\d+)\b", RegexOptions.IgnoreCase);
    private static readonly ConcurrentDictionary<string, bool> HeaderCache = new();
    /// <summary>Prompt images withheld from Swarm's text encoder: the Ideogram 4.6 encode sends them to the model as reference latents.</summary>
    private static readonly ConditionalWeakTable<T2IParamInput, List<Image>> HeldPromptImages = new();
    /// <summary>True once SwarmUI's own sampler knows the 4.6 schedule (upstream PR 1615); the override below then stays off.</summary>
    private static readonly Lazy<bool> NativeSigmas = new(() =>
    {
        string sampler = Path.Combine(ComfyUIBackendExtension.Folder ?? "src/BuiltinExtensions/ComfyUIBackend", "ExtraNodes/SwarmComfyCommon/SwarmKSampler.py");
        return File.Exists(sampler) && File.ReadAllText(sampler).Contains("Ideogram46");
    });

    public override void PopulateMetadata()
    {
        ExtensionAuthor = "Furkan Gozukara";
        Description = "Ideogram 4.6 in SwarmUI: the official magic prompt, image edits with up to 20,480 reference tokens, the 4.6 sigma schedule, snapback and prompt batches, on SwarmUI's native Ideogram 4 workflow.";
        Version = "1.0.0";
        ReadmeURL = "https://github.com/FurkanGozukara/SwarmUI_Premium_Extensions/tree/main/Ideogram46";
    }

    public override void OnPreInit()
    {
        ComfyUIBackendExtension.NodeToFeatureMap["SEIdeogram46Encode"] = Feature;
    }

    private static T2IRegisteredParam<T> Add<T>(T2IParamType type)
    {
        T2IRegisteredParam<T> param = T2IParamTypes.Register<T>(type);
        OwnParams.Add(param.Type);
        return param;
    }

    public override void OnInit()
    {
        T2IParamGroup group = new("Ideogram 4.6", Open: true, OrderPriority: -4,
            Description: "Write your idea in any language, or a JSON caption. Attach images to the prompt to edit or combine them (@image1 is the image that is edited). Official recipe: 12 steps, Euler, CFG 1, scheduler Ideogram 4 Default. Seed, steps, CFG, Megapixels, aspect ratio and LoRAs still use the normal controls.");
        Enabled = Add<bool>(new("Ideogram 4.6 Advanced", "Run Ideogram 4.6 like ComfyUI's official workflow: magic prompt, prompt images as reference latents (edits), the result size of edits and the snapback. Only applies to Ideogram 4.6 models.",
            "false", IgnoreIf: "false", Group: group, FeatureFlag: Feature, OrderPriority: -20));
        Magic = Add<string>(new("Ideogram 4.6 Magic Prompt", "On: Ideogram's magic prompt (Qwen3-VL 8B with the official LoRA) turns your idea, in any language, into the JSON caption Ideogram 4.6 was trained on; with prompt images it looks at them and writes the edit instruction. Off: your text goes to the model as written. A JSON caption is always used as written. The prompt the model received is saved in the image metadata as ideogram46_caption.",
            MagicModes[0], GetValues: _ => MagicModes, Group: group, FeatureFlag: Feature, DependNonDefault: Enabled.Type.ID, OrderPriority: -10));
        EditSize = Add<string>(new("Ideogram 4.6 Edit Size", "Result size of an edit (text to image always uses Width x Height). Auto: image 1's shape at the pixel count of Width x Height. Original: image 1's own size, like Ideogram's pipeline (up to 4096x4096). Exact: always Width x Height.",
            SizeModes[0], GetValues: _ => SizeModes, Group: group, FeatureFlag: Feature, DependNonDefault: Enabled.Type.ID, OrderPriority: -9));
        ReferenceSize = Add<string>(new("Ideogram 4.6 Reference Size", "Original: prompt images are encoded at their own size like Ideogram's pipeline (up to 4096x4096 each, 20,480 reference tokens in total; larger sets are scaled down together). Match: images larger than the result are scaled to its size, faster for big photos.",
            ReferenceModes[0], GetValues: _ => ReferenceModes, Group: group, FeatureFlag: Feature, DependNonDefault: Enabled.Type.ID, OrderPriority: -8));
        Snapback = Add<bool>(new("Ideogram 4.6 Snapback", "Ideogram's snapback for edits: pixels the edit did not change are copied back from image 1, so faces, text and background stay exactly as they were. Best for local edits of one image; turn it off for restyles and multi-image compositions. Edits made at image 1's shape come back at its exact size. Text to image is never changed.",
            "true", Group: group, FeatureFlag: Feature, DependNonDefault: Enabled.Type.ID, OrderPriority: -7));
        Threshold = Add<double>(new("Ideogram 4.6 Snapback Threshold", "Pixel change (0-255) below which the snapback copies image 1 back. Official 15.",
            "15", Min: 0, Max: 255, Step: 0.5, Group: group, FeatureFlag: Feature, DependNonDefault: Enabled.Type.ID, OrderPriority: -6.9, IsAdvanced: true));
        Blur = Add<double>(new("Ideogram 4.6 Snapback Blur", "Blur of the change mask in pixels. Official 8.",
            "8", Min: 0, Max: 64, Step: 0.5, Group: group, FeatureFlag: Feature, DependNonDefault: Enabled.Type.ID, OrderPriority: -6.8, IsAdvanced: true));
        Feather = Add<double>(new("Ideogram 4.6 Snapback Feather", "Feather of the change mask edges in pixels. Official 60.",
            "60", Min: 0, Max: 512, Step: 1, Group: group, FeatureFlag: Feature, DependNonDefault: Enabled.Type.ID, OrderPriority: -6.7, IsAdvanced: true));
        ShadeMatch = Add<bool>(new("Ideogram 4.6 Snapback Shade Match", "Match the shading of the copied pixels to the edit's. Official on.",
            "true", Group: group, FeatureFlag: Feature, DependNonDefault: Enabled.Type.ID, OrderPriority: -6.6, IsAdvanced: true));
        MaxLength = Add<int>(new("Ideogram 4.6 Magic Prompt Max Length", "Token limit of the magic prompt's answer (the official template uses 8192). Too low cuts the JSON caption.",
            "8192", Min: 512, Max: 32768, Step: 256, Group: group, FeatureFlag: Feature, DependNonDefault: Enabled.Type.ID, OrderPriority: -6.5, IsAdvanced: true));
        PromptList = Add<string>(new("Ideogram 4.6 Prompt List", "Extra prompts for Generate prompt batch. Add prompts or import .txt files or a folder; each file is one complete prompt, JSON captions included. The main prompt runs first, then the list, with the same captured settings and attached images.",
            "[]", ViewType: ParamViewType.BIG, Group: group, FeatureFlag: Feature, DependNonDefault: Enabled.Type.ID, OrderPriority: 5, IntentionalUnused: true));
        T2IParamInput.SpecialParameterHandlers.Add(PrepareInput);
        // Early handlers run outside Swarm's readable-error catch: report our validation failures at the late stage.
        T2IParamInput.LateSpecialParameterHandlers.Insert(0, input =>
        {
            if (input.ExtraMeta.TryGetValue(InputError, out object error))
            {
                throw new SwarmUserErrorException(error.ToString());
            }
        });
        // After the model loads (-15), before the native positive (-8) and negative (-7) encoders; restored before the save step (10).
        WorkflowGenerator.AddStep(HoldPromptImages, -8.5);
        // After the native encoders, before the main sampler (-5).
        WorkflowGenerator.AddStep(ApplyEncode, -6.5);
        // Just after the main sampler, before the refiner (-4).
        WorkflowGenerator.AddStep(ApplySigmas, -4.99);
        // After the VAE decode (1), before segments (5) and the save step (10).
        WorkflowGenerator.AddStep(ApplySnapback, 1.5);
        WorkflowGenerator.AddStep(RestorePromptImages, 9.9);
        ScriptFiles.Add("Assets/ideogram46.js");
    }

    /// <summary>SwarmUI classes 4.6 checkpoints as Ideogram 4; only 4.6 has the reference latent projection (ComfyUI's detection too).</summary>
    public static bool IsIdeogram46(T2IModel model)
    {
        if (model?.ModelClass?.CompatClass?.ID != "ideogram-4" || Path.GetExtension(model.RawFilePath) is not (".safetensors" or ".sft"))
        {
            return false;
        }
        return HeaderCache.GetOrAdd(model.RawFilePath, path =>
        {
            JObject header = File.Exists(path) ? T2IModel.GetMetadataHeaderFrom(path) : null;
            return header is not null && (header.ContainsKey("ref_latent_proj.weight") || header.ContainsKey("model.diffusion_model.ref_latent_proj.weight"));
        });
    }

    private static bool Active(T2IParamInput input) => input.Get(Enabled, false) && IsIdeogram46(input.Get(T2IParamTypes.Model));

    private static void PrepareInput(T2IParamInput input)
    {
        input.ExtraMeta.Remove(InputError);
        bool ideogram46 = IsIdeogram46(input.Get(T2IParamTypes.Model));
        // Ideogram 4.6's INT8 ConvRot Qwen3-VL 8B (the same file as Qwen Image 2.1's): use it instead of letting Swarm download Ideogram 4's FP8 encoder.
        if (ideogram46 && !input.TryGet(T2IParamTypes.QwenModel, out _) && Program.T2IModelSets.TryGetValue("Clip", out T2IModelHandler clips)
            && clips.Models.TryGetValue(TextEncoder, out T2IModel encoder))
        {
            input.Set(T2IParamTypes.QwenModel, encoder);
        }
        if (!input.Get(Enabled, false))
        {
            return;
        }
        if (!ideogram46)
        {
            // Presets only change their own keys. A leftover switch must never affect another model.
            foreach (T2IParamType param in OwnParams)
            {
                input.Remove(param);
            }
            input.RequiredFlags.Remove(Feature);
            return;
        }
        if (input.Get(T2IParamTypes.PromptVideos, []).Count > 0 || input.Get(T2IParamTypes.PromptAudios, []).Count > 0)
        {
            input.ExtraMeta[InputError] = "Ideogram 4.6 takes image attachments only. Remove the video and audio attachments.";
            return;
        }
        int count = input.Get(T2IParamTypes.PromptImages, []).Count;
        Match missing = ReferenceAlias.Matches(input.Get(T2IParamTypes.Prompt, "")).FirstOrDefault(m => !int.TryParse(m.Groups[1].Value, out int n) || n < 1 || n > count);
        if (missing is not null)
        {
            input.ExtraMeta[InputError] = $"{missing.Value} has no matching prompt image. Update the prompt after removing or reordering attachments.";
        }
    }

    /// <summary>Ideogram 4.6 reads the prompt images as reference latents: keep them out of Swarm's text encoder.</summary>
    private static void HoldPromptImages(WorkflowGenerator g)
    {
        if (Active(g.UserInput) && g.UserInput.TryGet(T2IParamTypes.PromptImages, out List<Image> images))
        {
            HeldPromptImages.AddOrUpdate(g.UserInput, images);
            g.UserInput.Remove(T2IParamTypes.PromptImages);
        }
    }

    private static void RestorePromptImages(WorkflowGenerator g)
    {
        if (HeldPromptImages.TryGetValue(g.UserInput, out List<Image> images))
        {
            g.UserInput.Set(T2IParamTypes.PromptImages, images);
            HeldPromptImages.Remove(g.UserInput);
        }
    }

    /// <summary>Prompt (magic prompt) and conditioning of the ComfyUI preset: SEIdeogram46SwarmInputs -> SEIdeogram46Prompt ->
    /// SEIdeogram46Encode on the native text encoder and VAE; its conditioning and latent feed the native sampler.</summary>
    private static void ApplyEncode(WorkflowGenerator g)
    {
        if (!Active(g.UserInput) || !g.IsIdeogram4())
        {
            return;
        }
        if (!g.Features.Contains(Feature))
        {
            throw new SwarmUserErrorException("Ideogram 4.6 Advanced needs the updated SECoursesAudioTools nodes on the ComfyUI backend. Run the SwarmUI updater, then restart the backend.");
        }
        List<Image> images = HeldPromptImages.TryGetValue(g.UserInput, out List<Image> held) ? held : [];
        JArray references = [.. images.Select(image => image.Type.MetaType == MediaMetaType.Image ? image.AsBase64
            : throw new SwarmUserErrorException("Ideogram 4.6 takes image attachments only. Remove the video and audio attachments."))];
        int width = g.UserInput.GetImageWidth(), height = g.UserInput.GetImageHeight();
        // Native <bbox[...]:desc> tags become Ideogram's JSON elements, as in Swarm's own encoder.
        string prompt = T2IPromptHandling.ProcessPromptForModel(new PromptRegion(g.UserInput.Get(T2IParamTypes.Prompt, "")).GlobalPrompt, g.UserInput.Get(T2IParamTypes.Model), width, height);
        string inputs = g.CreateNode("SEIdeogram46SwarmInputs", new JObject()
        {
            ["prompt"] = prompt,
            ["references_json"] = references.ToString(Formatting.None)
        });
        string magic = g.UserInput.Get(Magic, MagicModes[0]);
        JObject promptInputs = new()
        {
            ["references"] = WorkflowGenerator.NodePath(inputs, 0),
            ["magic_prompt"] = magic,
            ["seed"] = g.UserInput.Get(T2IParamTypes.Seed, 0),
            ["width"] = width,
            ["height"] = height,
            ["max_length"] = g.UserInput.Get(MaxLength, 8192)
        };
        if (magic == MagicModes[0])
        {
            if (!Program.T2IModelSets.TryGetValue("LoRA", out T2IModelHandler loras) || !loras.Models.TryGetValue(MagicLora, out T2IModel lora))
            {
                throw new SwarmUserErrorException($"The Ideogram 4.6 magic prompt needs {MagicLora} in your LoRA folder. Download the Ideogram 4.6 Core Bundle with the SECourses model downloader, or set Ideogram 4.6 Magic Prompt to Off.");
            }
            // The LoRA changes only the text encoder copy that writes the caption (the official graph's LoraLoader 0 / 1).
            string loraNode = g.CreateNode("LoraLoader", new JObject()
            {
                ["model"] = g.CurrentModel.Path,
                ["clip"] = g.CurrentTextEnc.Path,
                ["lora_name"] = lora.ToString(g.ModelFolderFormat),
                ["strength_model"] = 0.0,
                ["strength_clip"] = 1.0
            });
            promptInputs["magic_clip"] = WorkflowGenerator.NodePath(loraNode, 1);
        }
        string prepared = g.CreateNode("SEIdeogram46Prompt", promptInputs);
        string encode = g.CreateNode("SEIdeogram46Encode", new JObject()
        {
            ["clip"] = g.CurrentTextEnc.Path,
            ["vae"] = g.CurrentVae.Path,
            ["references"] = WorkflowGenerator.NodePath(prepared, 0),
            ["width"] = width,
            ["height"] = height,
            ["size_mode"] = g.UserInput.Get(EditSize, SizeModes[0]),
            ["reference_size"] = g.UserInput.Get(ReferenceSize, ReferenceModes[0]),
            ["batch_size"] = g.UserInput.Get(T2IParamTypes.BatchSize, 1)
        });
        g.FinalPrompt = [encode, 0];
        // An init image (image to image) keeps Swarm's own latent; otherwise the result size comes from the encode (edits).
        if (!g.UserInput.TryGet(T2IParamTypes.InitImage, out Image _))
        {
            g.CurrentMedia = g.CurrentMedia.WithPath([encode, 1]);
            g.NodeHelpers[EncodeHelper] = encode;
        }
        if (images.Count > 0)
        {
            g.NodeHelpers[Image1Helper] = encode;
        }
        g.CreateNode("SwarmAddSaveMetadataWS", new JObject()
        {
            ["key"] = "ideogram46_caption",
            ["value"] = WorkflowGenerator.NodePath(prepared, 1)
        });
    }

    /// <summary>Swarm's sampler computes Ideogram 4.0 sigmas for every Ideogram 4 model: for 4.6 the native sampler node is replaced in
    /// place (same id, so its consumers keep working) by ComfyUI's Ideogram 4 Scheduler with the 4.6 values (mu 1.25, std 2.25,
    /// alpha 0.25) in a SamplerCustomAdvanced, like the official graph. Off once SwarmUI's sampler supports 4.6 itself.</summary>
    private static void ApplySigmas(WorkflowGenerator g)
    {
        if (NativeSigmas.Value || !IsIdeogram46(g.UserInput.Get(T2IParamTypes.Model)))
        {
            return;
        }
        foreach (JProperty node in g.Workflow.Properties().Where(p => p.Value.Value<string>("class_type") == "SwarmKSampler"
            && p.Value["inputs"]?.Value<string>("scheduler")?.ToLowerInvariant() == "ideogram4").ToList())
        {
            JObject inputs = (JObject)node.Value["inputs"];
            int steps = inputs.Value<int>("steps"), start = inputs.Value<int>("start_at_step"), end = inputs.Value<int>("end_at_step");
            bool sized = g.NodeHelpers.TryGetValue(EncodeHelper, out string encode);
            string scheduler = g.CreateNode("Ideogram4Scheduler", new JObject()
            {
                ["steps"] = steps,
                ["width"] = sized ? WorkflowGenerator.NodePath(encode, 2) : g.UserInput.GetImageWidth(),
                ["height"] = sized ? WorkflowGenerator.NodePath(encode, 3) : g.UserInput.GetImageHeight(),
                ["mu"] = 1.25,
                ["std"] = 2.25,
                ["alpha"] = 0.25
            });
            JArray sigmas = WorkflowGenerator.NodePath(scheduler, 0);
            if (start > 0)
            {
                sigmas = WorkflowGenerator.NodePath(g.CreateNode("SplitSigmas", new JObject() { ["sigmas"] = sigmas, ["step"] = start }), 1);
            }
            if (end < steps)
            {
                sigmas = WorkflowGenerator.NodePath(g.CreateNode("SplitSigmas", new JObject() { ["sigmas"] = sigmas, ["step"] = end }), 0);
            }
            // Official: BasicGuider, no CFG. A CFG above 1 uses the negative prompt.
            double cfg = inputs.Value<double>("cfg");
            string guider = cfg <= 1 ? g.CreateNode("BasicGuider", new JObject() { ["model"] = inputs["model"], ["conditioning"] = inputs["positive"] })
                : g.CreateNode("CFGGuider", new JObject() { ["model"] = inputs["model"], ["positive"] = inputs["positive"], ["negative"] = inputs["negative"], ["cfg"] = cfg });
            string noise = inputs.Value<string>("add_noise") == "disable" ? g.CreateNode("DisableNoise", new JObject())
                : g.CreateNode("RandomNoise", new JObject() { ["noise_seed"] = inputs["noise_seed"] });
            string sampler = g.CreateNode("KSamplerSelect", new JObject() { ["sampler_name"] = inputs["sampler_name"] });
            g.Workflow[node.Name] = new JObject()
            {
                ["class_type"] = "SamplerCustomAdvanced",
                ["inputs"] = new JObject()
                {
                    ["noise"] = WorkflowGenerator.NodePath(noise, 0),
                    ["guider"] = WorkflowGenerator.NodePath(guider, 0),
                    ["sampler"] = WorkflowGenerator.NodePath(sampler, 0),
                    ["sigmas"] = sigmas,
                    ["latent_image"] = inputs["latent_image"]
                }
            };
        }
    }

    /// <summary>Edits: Ideogram's snapback against image 1 and the result at image 1's size (SEIdeogram46Snapback).</summary>
    private static void ApplySnapback(WorkflowGenerator g)
    {
        if (!g.NodeHelpers.TryGetValue(Image1Helper, out string encode) || g.CurrentMedia?.DataType != WGNodeData.DT_IMAGE)
        {
            return;
        }
        string snapback = g.CreateNode("SEIdeogram46Snapback", new JObject()
        {
            ["images"] = g.CurrentMedia.Path,
            ["image1"] = WorkflowGenerator.NodePath(encode, 4),
            ["enabled"] = g.UserInput.Get(Snapback, true),
            ["change_threshold"] = g.UserInput.Get(Threshold, 15.0),
            ["blur"] = g.UserInput.Get(Blur, 8.0),
            ["feather"] = g.UserInput.Get(Feather, 60.0),
            ["shade_match"] = g.UserInput.Get(ShadeMatch, true),
            ["match_original_size"] = true
        });
        g.CurrentMedia = g.CurrentMedia.WithPath([snapback, 0]);
    }
}
