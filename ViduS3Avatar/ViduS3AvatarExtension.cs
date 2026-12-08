using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using SwarmUI.Accounts;
using SwarmUI.Builtin_ComfyUIBackend;
using SwarmUI.Core;
using SwarmUI.Media;
using SwarmUI.Text2Image;
using SwarmUI.Utils;

namespace FurkanGozukara.SwarmExtensions.ViduS3Avatar;

/// <summary>Vidu S3 Avatar Mini in SwarmUI: the Init Image (the person) and the attached voice or song become one lip-synced
/// talking or singing video as long as the audio, through the SECoursesAudioTools Vidu S3 nodes (19B backbone in 0.5 s
/// autoregressive chunks, 2x refiner, LightVAE). Qwen3.5 9B describes the photo into the official per-segment prompt
/// timeline; the sampler saves the MP4 with the original audio.</summary>
public class ViduS3AvatarExtension : Extension
{
    private const string Feature = "secourses_vidu_s3_avatar";
    private const string ModelMarker = "vidu_s3_avatar_mini";
    private const string DacDefault = "Vidu_S3_DAC_Audio_Encoder_FP32.safetensors";
    private const string Wav2VecDefault = "Vidu_S3_Wav2Vec2_Base_960h_FP32.safetensors";
    private const string FullDecoder = "none - full Wan 2.2 VAE decoder";
    private static readonly string[] Resolutions = ["384 - output 1024x576 at 16:9", "512 - official default - output 1376x768 at 16:9",
        "768 - output 2048x1152 at 16:9", "360p - output 1280x704 at 16:9", "480p - output 1696x960 at 16:9",
        "540p - output 1920x1088 at 16:9", "720p - output 2560x1440 at 16:9", "1080p - output 3840x2176 at 16:9"];
    private static readonly string[] EncodingPresets = ["ultrafast", "superfast", "veryfast", "faster", "fast", "medium", "slow", "slower", "veryslow"];
    private static T2IRegisteredParam<bool> Enabled, AutoDescribe, Refiner2x, FullWanDecoder, MouthEnhancement;
    private static T2IRegisteredParam<T2IModel> RefinerModel, TextEncoder, PromptWriter, Vae, LightDecoder;
    private static T2IRegisteredParam<string> Performance, Dac, Wav2Vec;
    private static readonly List<T2IParamType> AllParams = [];
    // Sampler inputs keyed by the Python input names of SEViduS3AvatarSampler, so they map 1:1 onto the node.
    private static readonly Dictionary<string, T2IRegisteredParam<bool>> Toggles = [];
    private static readonly Dictionary<string, T2IRegisteredParam<int>> Integers = [];
    private static readonly Dictionary<string, T2IRegisteredParam<double>> Numbers = [];
    private static readonly Dictionary<string, T2IRegisteredParam<string>> Strings = [];

    public override void PopulateMetadata()
    {
        ExtensionAuthor = "Furkan Gozukara";
        Description = "Vidu S3 Avatar Mini: Init Image + attached voice or song to a long lip-synced talking or singing video, with the 2x refiner, a Qwen3.5 9B prompt writer that describes your photo, a VRAM saver and mouth enhancement.";
        Version = "1.0.0";
        ReadmeURL = "https://github.com/FurkanGozukara/SwarmUI_Premium_Extensions/tree/main/ViduS3Avatar";
    }

    public override void OnPreInit()
    {
        ComfyUIBackendExtension.NodeToFeatureMap["SEViduS3AvatarSampler"] = Feature;
    }

    public override void OnInit()
    {
        T2IParamGroup group = new("Vidu S3 Avatar", Open: true, OrderPriority: 8.6,
            Description: "Select the Vidu S3 Avatar Mini model, set an Init Image as the person and attach the voice or song to the prompt. The video is as long as the audio and follows the photo's shape. Prompt (optional), Seed and ordinary LoRAs apply; Width, Height, Steps, CFG, Video FPS (always 24) and refiner controls do not.");
        Enabled = T2IParamTypes.Register<bool>(new("Vidu S3 Avatar Enabled", "Use the dedicated Vidu S3 Avatar Mini workflow (Init Image + audio + optional prompt to a lip-synced video). Requires the updated SECoursesAudioTools node pack on the ComfyUI backend. Applies only when the main model is a Vidu S3 Avatar Mini file. No model downloads are performed.",
            "false", IgnoreIf: "false", Group: group, FeatureFlag: Feature, OrderPriority: -20));
        AllParams.Add(Enabled.Type);
        Performance = Text("performance", "Performance", "speech", "speech for talking, singing for songs: the prompt the preset writes asks for the matching mouth movement.", ["speech", "singing"]);
        Text("resolution", "Resolution", Resolutions[1], "Official backbone area presets (official default 512). The refiner doubles width and height; the shape follows the Init Image. Higher presets need much more VRAM and time: turn the VRAM Saver on at 768 and above.", Resolutions);
        AutoDescribe = T2IParamTypes.Register<bool>(new("Vidu S3 Avatar Auto Describe", "ON: Qwen3.5 9B looks at your photo and writes who it shows (man or woman, hair, glasses, beard, clothes), the place, the style and the framing into every segment of the prompt, which keeps the face true to the photo. Your prompt, if any, is kept as the action. A full seven-section prompt or a JSON timeline is always used as written. OFF uses a plain template.",
            "true", Group: group, FeatureFlag: Feature, DependNonDefault: Enabled.Type.ID, OrderPriority: AllParams.Count));
        AllParams.Add(AutoDescribe.Type);
        Refiner2x = Toggle("refiner_2x", "Refiner 2x", true, "Official recipe: the 13B refiner upscales every 0.5 s chunk 2x for sharp, detailed frames. Off decodes the backbone size directly (faster).");
        Toggle("vram_saver", "VRAM Saver", false, "Keeps the backbone's frame memory (about 8 GB at 512, 19 GB at 768, 27 GB at 720p) in system RAM and copies one layer at a time to the GPU: the same video with more VRAM left for the model. Turn it on at 768 and above and on GPUs with 24 GB or less.");
        Number("audio_start_seconds", "Audio Start Seconds", 0, 0, 100000, "Skip this much of the attached audio.");
        Number("duration_seconds", "Duration Seconds", 0, 0, 100000, "0 = the whole audio, otherwise this many seconds from Audio Start. The video length follows the audio.");
        MouthEnhancement = Toggle("mouth_enhancement", "Mouth Enhancement", false, "Aligned CodeFormer mouth-only restoration of every frame before export. Needs facerestore_models/codeformer.pth and insightface/models/buffalo_l/det_10g.onnx on the backend.");
        Number("mouth_fidelity", "Mouth Fidelity", .9, 0, 1, "CodeFormer fidelity (0.9 recommended).", 0.01, false, MouthEnhancement);
        Number("mouth_blend", "Mouth Blend", .7, 0, 1, "Feathered mouth-only blend; 0 leaves the frames unchanged.", 0.01, false, MouthEnhancement);
        Text("mouth_model", "Mouth Model", "codeformer.pth", "Existing checkpoint under models/facerestore_models. No automatic download.", null, true, MouthEnhancement);
        Text("mouth_detector", "Mouth Detector", "models/buffalo_l/det_10g.onnx", "Existing SCRFD detector under models/insightface. No automatic download.", null, true, MouthEnhancement);
        Text("attention", "Attention", "auto", "auto uses ComfyUI's attention (SageAttention with our launchers). sage forces SageAttention if installed; pytorch forces PyTorch attention; int8 (comfy kitchen) runs long attention with comfy-kitchen's INT8 kernel.", ["auto", "sage", "pytorch", "int8 (comfy kitchen)"], true);
        Text("live_preview", "Live Preview", "latent", "Live previews of the newest frames while sampling, or off.", ["latent", "off"], true);
        Integer("crf", "CRF", 17, 0, 51, "H.264 quality; lower means larger files and higher quality.", 1, true);
        Text("encoding_preset", "Encoding Preset", "fast", "H.264 encoding speed/compression tradeoff.", EncodingPresets, true);
        FullWanDecoder = T2IParamTypes.Register<bool>(new("Vidu S3 Avatar Full Wan Decoder", "Decode with the full Wan 2.2 VAE decoder instead of the official LightVAE decoder: slower and needs more VRAM.",
            "false", Group: group, FeatureFlag: Feature, DependNonDefault: Enabled.Type.ID, IsAdvanced: true, OrderPriority: 39));
        AllParams.Add(FullWanDecoder.Type);
        RefinerModel = Model("Vidu S3 Avatar Refiner Model", "Vidu S3 Avatar refiner (13B) under diffusion_models. Used with Refiner 2x on.", "Vidu_S3_Avatar_Refiner_INT8_ConvRot", "Stable-Diffusion", 40);
        TextEncoder = Model("Vidu S3 Avatar Text Encoder", "T5Gemma-9B text encoder of Vidu S3 (tokenizer inside the file) under text_encoders.", "Vidu_S3_T5Gemma_9B_Encoder_INT8_ConvRot", "Clip", 41);
        PromptWriter = Model("Vidu S3 Avatar Prompt Writer", "Qwen3.5 9B INT8 ConvRot under text_encoders: describes your photo for the prompt while Auto Describe is on.", "qwen3.5_9b_int8_convrot", "Clip", 42);
        Vae = Model("Vidu S3 Avatar VAE", "Wan 2.2 VAE: encodes the portrait and the refiner feedback frames.", "Wan/wan2.2_vae", "VAE", 43);
        LightDecoder = Model("Vidu S3 Avatar Light Decoder", "Official LightVAE decoder of Vidu S3 (fast, low VRAM).", "Vidu_S3_LightVAE_Decoder", "VAE", 44);
        Dac = T2IParamTypes.Register<string>(new("Vidu S3 Avatar DAC Encoder", "Vidu S3 48 kHz DAC audio encoder under models/audio_encoders. Existing local model file. No automatic download.",
            DacDefault, GetValues: s => AudioEncoderFiles(DacDefault, "dac"), ValidateValues: false, Group: group, FeatureFlag: Feature, DependNonDefault: Enabled.Type.ID, IsAdvanced: true, OrderPriority: 45));
        AllParams.Add(Dac.Type);
        Wav2Vec = T2IParamTypes.Register<string>(new("Vidu S3 Avatar Wav2Vec Encoder", "wav2vec2-base-960h speech features under models/audio_encoders. Existing local model file. No automatic download.",
            Wav2VecDefault, GetValues: s => AudioEncoderFiles(Wav2VecDefault, "wav2vec"), ValidateValues: false, Group: group, FeatureFlag: Feature, DependNonDefault: Enabled.Type.ID, IsAdvanced: true, OrderPriority: 46));
        AllParams.Add(Wav2Vec.Type);
        T2IParamInput.SpecialParameterHandlers.Add(input =>
        {
            // Presets only change their own keys: a leftover switch must never affect another model, and options sent
            // while the extension is off must neither require its backend node nor land in the metadata.
            if (!input.Get(Enabled, false) || !IsViduModel(input.Get(T2IParamTypes.Model)))
            {
                foreach (T2IParamType param in AllParams)
                {
                    input.Remove(param);
                }
                input.RequiredFlags.Remove(Feature);
                return;
            }
            // Swarm's preliminary loader does not know this architecture; this graph loads the model and its companions itself.
            input.Set(T2IParamTypes.NoLoadModels, true);
        });
        // Before the normal model loader (-15): it would load the checkpoint as an unknown architecture with default companions.
        WorkflowGenerator.AddStep(Generate, -16);
        ScriptFiles.Add("Assets/vidu_s3_avatar.js");

        T2IRegisteredParam<T2IModel> Model(string name, string help, string value, string subtype, double order)
        {
            T2IRegisteredParam<T2IModel> param = T2IParamTypes.Register<T2IModel>(new(name, help + " Existing local model file. No automatic download.", value, Subtype: subtype,
                Group: group, FeatureFlag: Feature, DependNonDefault: Enabled.Type.ID, IsAdvanced: true, OrderPriority: order));
            AllParams.Add(param.Type);
            return param;
        }
        T2IRegisteredParam<bool> Toggle(string key, string name, bool value, string help, bool advanced = false, T2IRegisteredParam<bool> master = null)
        {
            T2IRegisteredParam<bool> param = T2IParamTypes.Register<bool>(new("Vidu S3 Avatar " + name, help, value ? "true" : "false", Group: group, FeatureFlag: Feature,
                DependNonDefault: (master ?? Enabled).Type.ID, IsAdvanced: advanced, OrderPriority: AllParams.Count));
            AllParams.Add(param.Type);
            return Toggles[key] = param;
        }
        void Integer(string key, string name, int value, int min, int max, string help, int step = 1, bool advanced = false, T2IRegisteredParam<bool> master = null)
        {
            Integers[key] = T2IParamTypes.Register<int>(new("Vidu S3 Avatar " + name, help, value.ToString(CultureInfo.InvariantCulture), Min: min, Max: max, Step: step, Group: group, FeatureFlag: Feature,
                DependNonDefault: (master ?? Enabled).Type.ID, IsAdvanced: advanced, OrderPriority: AllParams.Count));
            AllParams.Add(Integers[key].Type);
        }
        void Number(string key, string name, double value, double min, double max, string help, double step = 0.01, bool advanced = false, T2IRegisteredParam<bool> master = null)
        {
            Numbers[key] = T2IParamTypes.Register<double>(new("Vidu S3 Avatar " + name, help, value.ToString(CultureInfo.InvariantCulture), Min: min, Max: max, Step: step, Group: group, FeatureFlag: Feature,
                DependNonDefault: (master ?? Enabled).Type.ID, IsAdvanced: advanced, OrderPriority: AllParams.Count));
            AllParams.Add(Numbers[key].Type);
        }
        T2IRegisteredParam<string> Text(string key, string name, string value, string help, string[] choices = null, bool advanced = false, T2IRegisteredParam<bool> master = null)
        {
            T2IRegisteredParam<string> param = T2IParamTypes.Register<string>(new("Vidu S3 Avatar " + name, help, value, GetValues: choices is null ? null : _ => [.. choices], Group: group, FeatureFlag: Feature,
                DependNonDefault: (master ?? Enabled).Type.ID, IsAdvanced: advanced, OrderPriority: AllParams.Count));
            AllParams.Add(param.Type);
            if (key != "performance")
            {
                Strings[key] = param;
            }
            return param;
        }
    }

    /// <summary>Swarm does not know this architecture; the downloader's file name (Vidu_S3_Avatar_Mini_INT8_ConvRot) identifies it.
    /// The refiner (Vidu_S3_Avatar_Refiner_...) is not a main model.</summary>
    private static bool IsViduModel(T2IModel model) =>
        model?.Name?.Replace('-', '_').Replace(' ', '_').Contains(ModelMarker, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Files in every model root's audio_encoders folder (the folder SwarmUI forwards to its ComfyUI), the default
    /// first, then the files whose name contains the hint.</summary>
    private static List<string> AudioEncoderFiles(string first, string hint)
    {
        List<string> files = [];
        try
        {
            foreach (string root in Program.ServerSettings.Paths.ActualModelRoots)
            {
                string folder = Path.Combine(root.Trim(), "audio_encoders");
                if (Directory.Exists(folder))
                {
                    files.AddRange(Directory.EnumerateFiles(folder, "*.safetensors", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')));
                }
            }
        }
        catch (Exception ex)
        {
            Logs.Debug($"Vidu S3 Avatar: could not list audio_encoders: {ex.Message}");
        }
        files = [.. files.Where(f => f != first).Distinct().OrderBy(f => f.Contains(hint, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(f => f, StringComparer.OrdinalIgnoreCase)];
        files.Insert(0, first);
        return files;
    }

    private static void Generate(WorkflowGenerator g)
    {
        if (!g.UserInput.Get(Enabled, false))
        {
            return;
        }
        if (!g.Features.Contains(Feature))
        {
            throw new SwarmUserErrorException("Vidu S3 Avatar needs the updated SECoursesAudioTools nodes on the ComfyUI backend. Run Windows_Install_or_Update_SwarmUI.bat and restart SwarmUI and its ComfyUI backend.");
        }
        AudioFile audio = null;
        if (g.UserInput.TryGet(T2IParamTypes.PromptAudios, out List<AudioFile> attached) && attached.Count > 0)
        {
            audio = attached[0];
        }
        else if (g.UserInput.TryGet(T2IParamTypes.VideoAudioInput, out AudioFile videoAudio))
        {
            audio = videoAudio;
        }
        if (audio is null)
        {
            throw new SwarmUserErrorException("Vidu S3 Avatar needs a voice or song: attach audio to the prompt (or set Video Audio Input).");
        }
        if (!g.UserInput.TryGet(T2IParamTypes.InitImage, out Image image))
        {
            throw new SwarmUserErrorException("Vidu S3 Avatar animates a photo: set an Init Image (the person and the first frame).");
        }
        if (image.Type.MetaType == MediaMetaType.Video)
        {
            throw new SwarmUserErrorException("Vidu S3 Avatar Init Image must be a still image.");
        }
        g.FinalLoadedModel = g.UserInput.Get(T2IParamTypes.Model);
        g.FinalLoadedModelList = [g.FinalLoadedModel];
        string loader = g.CreateNode("SEViduS3Loader", new JObject() { ["model_name"] = g.FinalLoadedModel.ToString(g.ModelFolderFormat) });
        JArray model = WorkflowGenerator.NodePath(loader, 0);
        model = ApplyLoras(g, model);
        string audioLoad = g.CreateAudioLoadNode(audio, "${promptaudios.0}");
        JArray picture = g.LoadImage(image, "${initimage}", false).Path;
        JObject inputsNode = new()
        {
            ["scene"] = g.UserInput.Get(T2IParamTypes.Prompt, "").Trim(),
            ["performance"] = g.UserInput.Get(Performance),
            ["audio"] = WorkflowGenerator.NodePath(audioLoad, 0),
            ["image"] = picture,
            ["auto_describe"] = g.UserInput.Get(AutoDescribe)
        };
        if (g.UserInput.Get(AutoDescribe))
        {
            // Loaded lazily by the node: a full seven-section prompt or a JSON timeline never loads it.
            string writer = g.CreateNode("CLIPLoader", new JObject()
            {
                ["clip_name"] = File(PromptWriter),
                ["type"] = "minimax",
                ["device"] = "default"
            });
            inputsNode["describe_clip"] = WorkflowGenerator.NodePath(writer, 0);
        }
        string prompter = g.CreateNode("SEViduS3Inputs", inputsNode);
        string textLoader = g.CreateNode("SEViduS3TextEncoderLoader", new JObject() { ["text_encoder_name"] = File(TextEncoder) });
        string prompts = g.CreateNode("SEViduS3PromptEncode", new JObject()
        {
            ["text_encoder"] = WorkflowGenerator.NodePath(textLoader, 0),
            ["prompt"] = WorkflowGenerator.NodePath(prompter, 0)
        });
        string audioEncoder = g.CreateNode("SEViduS3AudioEncoderLoader", new JObject()
        {
            ["dac_name"] = Folder(g.UserInput.Get(Dac, DacDefault)),
            ["wav2vec_name"] = Folder(g.UserInput.Get(Wav2Vec, Wav2VecDefault))
        });
        JObject inputs = new()
        {
            ["model"] = model,
            ["prompts"] = WorkflowGenerator.NodePath(prompts, 0),
            ["audio_encoder"] = WorkflowGenerator.NodePath(audioEncoder, 0),
            ["vae"] = g.CreateVAELoader(File(Vae)),
            ["audio"] = WorkflowGenerator.NodePath(prompter, 1),
            ["image"] = WorkflowGenerator.NodePath(prompter, 2),
            ["seed"] = g.UserInput.Get(T2IParamTypes.Seed),
            ["light_decoder"] = g.UserInput.Get(FullWanDecoder) ? FullDecoder : File(LightDecoder),
            ["filename_prefix"] = "video/Vidu_S3_Avatar/Swarm"
        };
        foreach ((string key, T2IRegisteredParam<bool> param) in Toggles) inputs[key] = g.UserInput.Get(param);
        foreach ((string key, T2IRegisteredParam<int> param) in Integers) inputs[key] = g.UserInput.Get(param);
        foreach ((string key, T2IRegisteredParam<double> param) in Numbers) inputs[key] = g.UserInput.Get(param);
        foreach ((string key, T2IRegisteredParam<string> param) in Strings) inputs[key] = g.UserInput.Get(param);
        if (g.UserInput.Get(Refiner2x))
        {
            string refiner = g.CreateNode("SEViduS3Loader", new JObject() { ["model_name"] = File(RefinerModel) });
            inputs["refiner"] = WorkflowGenerator.NodePath(refiner, 0);
        }
        // The sampler saves the MP4 with the original audio itself; its UI output is what Swarm shows and stores in History.
        g.CreateNode("SEViduS3AvatarSampler", inputs);
        g.SkipFurtherSteps = true;

        string File(T2IRegisteredParam<T2IModel> param) => g.UserInput.Get(param)?.ToString(g.ModelFolderFormat)
            ?? throw new SwarmUserErrorException($"Select {param.Type.Name} (an existing local file).");
        string Folder(string file) => file.Replace('\\', '/').Replace("/", g.ModelFolderFormat ?? "/");
    }

    /// <summary>LoRAs without a section (API requests) and global LoRAs (the LoRA list) on the Vidu backbone. Vidu S3 has no
    /// CLIP for them, so every LoRA loads model-only.</summary>
    private static JArray ApplyLoras(WorkflowGenerator g, JArray model)
    {
        if (!g.UserInput.TryGet(T2IParamTypes.Loras, out List<string> loras))
        {
            return model;
        }
        List<string> weights = g.UserInput.Get(T2IParamTypes.LoraWeights);
        List<string> confinements = g.UserInput.Get(T2IParamTypes.LoraSectionConfinement);
        T2IModelHandler handler = Program.T2IModelSets["LoRA"];
        for (int i = 0; i < loras.Count; i++)
        {
            int confinement = confinements is not null && confinements.Count > i ? int.Parse(confinements[i]) : -1;
            if (confinement > 0 || g.UserInput.DynamicLoraIndices.Contains(i))
            {
                continue;
            }
            if (!handler.Models.TryGetValue(loras[i] + ".safetensors", out T2IModel lora) && !handler.Models.TryGetValue(loras[i], out lora))
            {
                throw new SwarmUserErrorException($"LoRA Model '{loras[i]}' not found in the model set.");
            }
            g.FinalLoadedModelList.Add(lora);
            float weight = weights is null || i >= weights.Count ? 1 : float.Parse(weights[i], CultureInfo.InvariantCulture);
            string node = g.CreateNode("LoraLoaderModelOnly", new JObject()
            {
                ["model"] = model,
                ["lora_name"] = lora.ToString(g.ModelFolderFormat),
                ["strength_model"] = weight
            }, g.GetStableDynamicID(2000, i), false);
            model = [node, 0];
        }
        return model;
    }
}
