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

namespace FurkanGozukara.SwarmExtensions.SenseNovaRealita;

/// <summary>SenseNova Realita in SwarmUI: the Init Image (the person) plus words to speak, words and a short voice clip, or a
/// complete recording become one talking 24 FPS video of any length, through the SECoursesAudioTools Realita nodes (17-frame
/// chunks, 4 steps each). Qwen3.5 9B describes the photo and Whisper writes the words of a recording into the official script;
/// the sampler saves the MP4 with sound.</summary>
public class SenseNovaRealitaExtension : Extension
{
    private const string Feature = "secourses_sensenova_realita";
    private const string ModelMarker = "sensenova_realita";
    private const string WhisperDefault = "LongCat_Whisper_Large_V3_fp16.safetensors";
    // The choices of realita_nodes.py and realita_script.py, spelled exactly as there.
    private static readonly string[] AudioUses = ["Realita speaks the script", "speak in the voice of the audio", "lip-sync to the audio"];
    private static readonly string[] Shapes = ["exact width x height", "follow the photo"];
    private static readonly string[] Languages = ["auto", "Arabic", "Chinese", "Dutch", "English", "French", "German", "Greek", "Hebrew", "Hindi", "Indonesian", "Italian", "Japanese",
        "Korean", "Polish", "Portuguese", "Russian", "Spanish", "Thai", "Turkish", "Vietnamese"];
    private static readonly string[] EncodingPresets = ["ultrafast", "superfast", "veryfast", "faster", "fast", "medium", "slow", "slower", "veryslow"];
    private const int MinSize = 256, MaxSize = 2048;
    private static T2IRegisteredParam<bool> Enabled, DescribePhoto;
    private static T2IRegisteredParam<string> AudioUse, Whisper;
    private static T2IRegisteredParam<AudioFile> Audio;
    private static T2IRegisteredParam<T2IModel> TextEncoder, PhotoDescriber, VideoVae, AudioVae;
    private static readonly List<T2IParamType> AllParams = [];
    // Node inputs keyed by node class, then by the Python input name, so every control maps 1:1 onto its node input.
    private static readonly Dictionary<string, Dictionary<string, Func<T2IParamInput, JToken>>> NodeInputs = new()
    {
        ["SERealitaScript"] = [],
        ["SERealitaEncode"] = [],
        ["SERealitaSampler"] = []
    };

    public override void PopulateMetadata()
    {
        ExtensionAuthor = "Furkan Gozukara";
        Description = "SenseNova Realita: one photo plus typed words, words and a voice clip, or a complete recording to a talking video of any length, with a script written for you (Qwen3.5 9B describes the photo, Whisper writes the words of a recording and checks the words Realita speaks).";
        Version = "1.1.0";
        ReadmeURL = "https://github.com/FurkanGozukara/SwarmUI_Premium_Extensions/tree/main/SenseNovaRealita";
    }

    public override void OnPreInit()
    {
        ComfyUIBackendExtension.NodeToFeatureMap["SERealitaSampler"] = Feature;
    }

    public override void OnInit()
    {
        T2IParamGroup group = new("SenseNova Realita", Open: true, OrderPriority: 8.6,
            Description: "Select the SenseNova Realita model and set an Init Image as the person. Then write the words to speak in the prompt, or add audio: a complete recording to lip-sync, or a short voice clip that speaks your words. Prompt, Seed, Width, Height and ordinary LoRAs apply; Steps, CFG, Video FPS (always 24), frame counts and refiner controls do not.");
        Enabled = T2IParamTypes.Register<bool>(new("SenseNova Realita Enabled", "Use the dedicated SenseNova Realita workflow (photo + words or audio to a talking video of any length). Requires the updated SECoursesAudioTools node pack on the ComfyUI backend. Applies only when the main model is a SenseNova Realita file. No model downloads are performed.",
            "false", IgnoreIf: "false", Group: group, FeatureFlag: Feature, OrderPriority: -20));
        AllParams.Add(Enabled.Type);
        AudioUse = Text("SERealitaScript", "audio_use", "Audio Use", AudioUses[2], "What the audio is for. Lip-sync: the person performs your complete recording, which stays the soundtrack; the prompt is optional and gives directions. Voice: the prompt is spoken in the voice of a short clip. Realita speaks: the prompt is spoken in a voice of Realita's own and audio is ignored. Without audio Realita always speaks the prompt itself.", AudioUses);
        Audio = T2IParamTypes.Register<AudioFile>(new("SenseNova Realita Audio", "The complete recording to lip-sync, or a short clip of the voice that speaks your words. Audio attached to the prompt works too.",
            null, Group: group, FeatureFlag: Feature, DependNonDefault: Enabled.Type.ID, OrderPriority: AllParams.Count, DoNotPreview: true));
        AllParams.Add(Audio.Type);
        Text("SERealitaScript", "language", "Language", "auto", "Language of the spoken words. auto reads it from the prompt or the recording.", Languages);
        Text("SERealitaScript", "voice", "Voice", "", "When Realita speaks in its own voice: describe the voice, e.g. a warm low-pitched male voice. Empty = it fits the person.");
        Text("SERealitaScript", "performance", "Performance Direction", "", "How the person performs in the whole video, e.g. speaks like an enthusiastic teacher.");
        Text("SERealitaScript", "gestures", "Gestures", "natural", "natural: face, head and some hand gestures. calm: small face movements only. lively: more hands and body.", ["natural", "calm", "lively"]);
        Text("SERealitaScript", "speaking_speed", "Speaking Speed", "normal", "When the prompt is spoken: how much time every sentence gets.", ["slow", "normal", "fast"]);
        Text("SERealitaEncode", "shape", "Video Shape", Shapes[0], "exact: the video has your Width x Height. follow the photo: the same number of pixels in the shape of your photo (between 9:16 and 16:9), so a portrait photo gives a vertical video.", Shapes);
        DescribePhoto = Toggle("SERealitaScript", "describe", "Describe Photo", true, "ON (best): Qwen3.5 9B looks at your photo and writes who it shows, the clothes, the place and the framing into the script. OFF uses a plain template.");
        Toggle("SERealitaScript", "transcribe", "Transcribe Recording", true, "ON (best): Whisper writes the words of a lip-sync recording and their times into the script. OFF: the sound alone drives the mouth.", true);
        Toggle("SERealitaSampler", "check_words", "Check Words", true, "ON (best): when Realita speaks your prompt, Whisper listens to every finished part, and a part with missing words is made again, up to two times. OFF makes every part once. Not used for a recording: there every word is already in the sound.");
        Integer("SERealitaScript", "gesture_seed", "Gesture Seed", 0, 0, int.MaxValue, "Another number gives another order of gestures.", true);
        Integer("SERealitaSampler", "steps", "Steps Per Chunk", 4, 1, 16, "4 is what Realita was distilled for.", true);
        Text("SERealitaSampler", "history", "History", "auto", "Where the memory of the finished chunks is kept. auto: on the GPU when it fits next to the model, otherwise in system RAM. The video is the same.", ["auto", "GPU", "system RAM"], true);
        Text("SERealitaSampler", "history_type", "History Type", "int8", "int8 needs half the memory of bf16.", ["int8", "bf16"], true);
        Text("SERealitaSampler", "live_preview", "Live Preview", "latent", "Live previews of the newest frames while sampling, or off.", ["latent", "off"], true);
        Integer("SERealitaSampler", "crf", "CRF", 17, 0, 51, "H.264 quality; lower means larger files and higher quality.", true);
        Text("SERealitaSampler", "encoding_preset", "Encoding Preset", "fast", "H.264 encoding speed/compression tradeoff.", EncodingPresets, true);
        TextEncoder = Model("SenseNova Realita Text Encoder", "MiniMax H3 Qwen3-VL 32B encoder (loaded as type minimax) under text_encoders.", "qwen3vl_32b_minimax_h3_int8_convrot", "Clip", 40);
        PhotoDescriber = Model("SenseNova Realita Photo Describer", "Qwen3.5 9B (loaded as type minimax) under text_encoders: describes your photo while Describe Photo is on.", "qwen3.5_9b_int8_convrot", "Clip", 41);
        VideoVae = Model("SenseNova Realita Video VAE", "MiniMax H3 video VAE.", "MiniMaxH3/minimax_h3_video_vae_int8_convrot", "VAE", 42);
        AudioVae = Model("SenseNova Realita Audio VAE", "MiniMax H3 audio VAE.", "MiniMaxH3/minimax_h3_audio_vae_fp32", "VAE", 43);
        Whisper = T2IParamTypes.Register<string>(new("SenseNova Realita Whisper Model", "Whisper large-v3 file under models/audio_encoders, for the words of a lip-sync recording and for Check Words. Existing local model file. No automatic download.",
            WhisperDefault, GetValues: _ => AudioEncoderFiles(WhisperDefault, "whisper"), ValidateValues: false, Group: group, FeatureFlag: Feature, DependNonDefault: Enabled.Type.ID, IsAdvanced: true, OrderPriority: 44));
        AllParams.Add(Whisper.Type);
        T2IParamInput.SpecialParameterHandlers.Add(input =>
        {
            // Presets only change their own keys: a leftover switch must never affect another model, and options sent
            // while the extension is off must neither require its backend node nor land in the metadata.
            if (!input.Get(Enabled, false) || !IsRealitaModel(input.Get(T2IParamTypes.Model)))
            {
                foreach (T2IParamType param in AllParams)
                {
                    input.Remove(param);
                }
                input.RequiredFlags.Remove(Feature);
                return;
            }
            // Swarm's preliminary loader would load the model as an ordinary MiniMax H3 with its default companions;
            // this graph loads the model and its companions itself.
            input.Set(T2IParamTypes.NoLoadModels, true);
        });
        // Before the normal model loader (-15).
        WorkflowGenerator.AddStep(Generate, -16);
        ScriptFiles.Add("Assets/sensenova_realita.js");

        T2IRegisteredParam<T2IModel> Model(string name, string help, string value, string subtype, double order)
        {
            T2IRegisteredParam<T2IModel> param = T2IParamTypes.Register<T2IModel>(new(name, help + " Existing local model file. No automatic download.", value, Subtype: subtype,
                Group: group, FeatureFlag: Feature, DependNonDefault: Enabled.Type.ID, IsAdvanced: true, OrderPriority: order));
            AllParams.Add(param.Type);
            return param;
        }
        T2IRegisteredParam<bool> Toggle(string node, string key, string name, bool value, string help, bool advanced = false)
        {
            T2IRegisteredParam<bool> param = T2IParamTypes.Register<bool>(new("SenseNova Realita " + name, help, value ? "true" : "false", Group: group, FeatureFlag: Feature,
                DependNonDefault: Enabled.Type.ID, IsAdvanced: advanced, OrderPriority: AllParams.Count));
            AllParams.Add(param.Type);
            NodeInputs[node][key] = input => input.Get(param, value);
            return param;
        }
        void Integer(string node, string key, string name, int value, int min, int max, string help, bool advanced = false)
        {
            T2IRegisteredParam<int> param = T2IParamTypes.Register<int>(new("SenseNova Realita " + name, help, value.ToString(CultureInfo.InvariantCulture), Min: min, Max: max, Step: 1, Group: group, FeatureFlag: Feature,
                DependNonDefault: Enabled.Type.ID, IsAdvanced: advanced, OrderPriority: AllParams.Count));
            AllParams.Add(param.Type);
            NodeInputs[node][key] = input => input.Get(param, value);
        }
        T2IRegisteredParam<string> Text(string node, string key, string name, string value, string help, string[] choices = null, bool advanced = false)
        {
            T2IRegisteredParam<string> param = T2IParamTypes.Register<string>(new("SenseNova Realita " + name, help, value, GetValues: choices is null ? null : _ => [.. choices], Group: group, FeatureFlag: Feature,
                DependNonDefault: Enabled.Type.ID, IsAdvanced: advanced, OrderPriority: AllParams.Count));
            AllParams.Add(param.Type);
            NodeInputs[node][key] = input => input.Get(param, value);
            return param;
        }
    }

    /// <summary>Swarm classes these files as MiniMax H3, so only the name identifies them: ours (SenseNova_Realita_V1_INT8_ConvRot)
    /// and Comfy-Org's (minimax_h3_sensenova_realita_v1_pruned_int8_convrot).</summary>
    private static bool IsRealitaModel(T2IModel model) =>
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
            Logs.Debug($"SenseNova Realita: could not list audio_encoders: {ex.Message}");
        }
        files = [.. files.Where(f => f != first).Distinct().OrderBy(f => f.Contains(hint, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(f => f, StringComparer.OrdinalIgnoreCase)];
        files.Insert(0, first);
        return files;
    }

    /// <summary>The attached audio: the Realita Audio parameter, else the prompt attachment, else Video Audio Input. Because Realita
    /// is a MiniMax H3 model, the MiniMaxH3References prompt uploader is active and stores attached audio in its own slot instead
    /// of Prompt Audios.</summary>
    private static AudioFile FindAudio(T2IParamInput input)
    {
        if (input.TryGet(Audio, out AudioFile own))
        {
            return own;
        }
        if (T2IParamTypes.Types.TryGetValue("minimaxhreferenceaudioone", out T2IParamType slot) && input.TryGetRaw(slot, out object raw) && raw is AudioFile slotAudio)
        {
            return slotAudio;
        }
        if (input.TryGet(T2IParamTypes.PromptAudios, out List<AudioFile> attached) && attached.Count > 0)
        {
            return attached[0];
        }
        return input.TryGet(T2IParamTypes.VideoAudioInput, out AudioFile videoAudio) ? videoAudio : null;
    }

    private static void Generate(WorkflowGenerator g)
    {
        if (!g.UserInput.Get(Enabled, false))
        {
            return;
        }
        if (!g.Features.Contains(Feature))
        {
            throw new SwarmUserErrorException("SenseNova Realita needs the updated SECoursesAudioTools nodes on the ComfyUI backend. Run Windows_Install_or_Update_SwarmUI.bat and restart SwarmUI and its ComfyUI backend.");
        }
        string imageParam = "${initimage}";
        if (!g.UserInput.TryGet(T2IParamTypes.InitImage, out Image image))
        {
            // The MiniMax H3 prompt uploader invites the photo as well.
            image = g.UserInput.Get(T2IParamTypes.PromptImages, []).FirstOrDefault()
                ?? throw new SwarmUserErrorException("SenseNova Realita animates a photo: set an Init Image (the person, clothes and place).");
            imageParam = "${promptimages.0}";
        }
        if (image.Type.MetaType == MediaMetaType.Video)
        {
            throw new SwarmUserErrorException("SenseNova Realita Init Image must be a still image.");
        }
        string text = g.UserInput.Get(T2IParamTypes.Prompt, "").Trim();
        string audioUse = g.UserInput.Get(AudioUse, AudioUses[2]);
        AudioFile audio = audioUse == AudioUses[0] ? null : FindAudio(g.UserInput);
        if (audio is null && audioUse == AudioUses[1])
        {
            throw new SwarmUserErrorException("SenseNova Realita Audio Use is set to speak in the voice of the audio: add a short voice clip in SenseNova Realita Audio (or attach it to the prompt).");
        }
        if (text.Length == 0 && (audio is null || audioUse != AudioUses[2]))
        {
            throw new SwarmUserErrorException("SenseNova Realita needs something to say: write the words in the prompt, or add a complete recording in SenseNova Realita Audio and set Audio Use to lip-sync.");
        }
        int width = g.UserInput.GetImageWidth(1344), height = g.UserInput.GetImageHeight(768);
        if (Math.Min(width, height) < MinSize || Math.Max(width, height) > MaxSize)
        {
            throw new SwarmUserErrorException($"SenseNova Realita makes videos from {MinSize} to {MaxSize} pixels per side; {width}x{height} is set. 1344x768 or 768x1344 work best.");
        }

        g.FinalLoadedModel = g.UserInput.Get(T2IParamTypes.Model);
        g.FinalLoadedModelList = [g.FinalLoadedModel];
        string unet = g.CreateNode("UNETLoader", new JObject()
        {
            ["unet_name"] = g.FinalLoadedModel.ToString(g.ModelFolderFormat),
            ["weight_dtype"] = "default"
        });
        JArray clip = ClipLoader(TextEncoder);
        JArray model = WorkflowGenerator.NodePath(unet, 0);
        // Like the core loader: LoRAs without a section (API requests) and global LoRAs (the LoRA list).
        (model, clip) = g.LoadLorasForConfinement(-1, model, clip);
        (model, clip) = g.LoadLorasForConfinement(0, model, clip);

        JObject scriptInputs = Inputs("SERealitaScript");
        scriptInputs["text"] = text;
        string whisper = g.UserInput.Get(Whisper, WhisperDefault).Replace('\\', '/').Replace("/", g.ModelFolderFormat ?? "/");
        scriptInputs["whisper_name"] = whisper;
        scriptInputs["picture"] = g.LoadImage(image, imageParam, false).Path;
        if (audio is not null)
        {
            string audioLoad = g.CreateAudioLoadNode(audio, "${sensenovarealitaaudio}");
            scriptInputs["audio"] = WorkflowGenerator.NodePath(audioLoad, 0);
        }
        if (g.UserInput.Get(DescribePhoto, true))
        {
            // Loaded lazily by the node: a finished Realita JSON script in the prompt never loads it.
            scriptInputs["describe_clip"] = ClipLoader(PhotoDescriber);
        }
        string script = g.CreateNode("SERealitaScript", scriptInputs);

        JObject encodeInputs = Inputs("SERealitaEncode");
        encodeInputs["clip"] = clip;
        encodeInputs["script"] = WorkflowGenerator.NodePath(script, 0);
        encodeInputs["picture"] = WorkflowGenerator.NodePath(script, 1);
        encodeInputs["width"] = (int)Utilities.RoundToPrecision(width, 32);
        encodeInputs["height"] = (int)Utilities.RoundToPrecision(height, 32);
        encodeInputs["audio_use"] = audioUse;
        if (audio is not null)
        {
            encodeInputs["audio"] = WorkflowGenerator.NodePath(script, 2);
        }
        string encoded = g.CreateNode("SERealitaEncode", encodeInputs);

        JObject samplerInputs = Inputs("SERealitaSampler");
        samplerInputs["model"] = model;
        samplerInputs["conditioning"] = WorkflowGenerator.NodePath(encoded, 0);
        samplerInputs["video_vae"] = g.CreateVAELoader(File(VideoVae));
        samplerInputs["audio_vae"] = g.CreateVAELoader(File(AudioVae));
        samplerInputs["seed"] = g.UserInput.Get(T2IParamTypes.Seed);
        samplerInputs["whisper_name"] = whisper;
        samplerInputs["filename_prefix"] = "video/Realita/Swarm";
        // The sampler saves the MP4 with its sound itself; its UI output is what Swarm shows and stores in History.
        g.CreateNode("SERealitaSampler", samplerInputs);
        g.SkipFurtherSteps = true;

        JObject Inputs(string node)
        {
            JObject inputs = [];
            foreach ((string key, Func<T2IParamInput, JToken> value) in NodeInputs[node])
            {
                inputs[key] = value(g.UserInput);
            }
            return inputs;
        }
        JArray ClipLoader(T2IRegisteredParam<T2IModel> param) => WorkflowGenerator.NodePath(g.CreateNode("CLIPLoader", new JObject()
        {
            ["clip_name"] = File(param),
            ["type"] = "minimax",
            ["device"] = "default"
        }), 0);
        string File(T2IRegisteredParam<T2IModel> param) => g.UserInput.Get(param)?.ToString(g.ModelFolderFormat)
            ?? throw new SwarmUserErrorException($"Select {param.Type.Name} (an existing local file).");
    }
}
