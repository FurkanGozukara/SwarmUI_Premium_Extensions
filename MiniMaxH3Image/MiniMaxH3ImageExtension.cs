using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SwarmUI.Accounts;
using SwarmUI.Builtin_ComfyUIBackend;
using SwarmUI.Core;
using SwarmUI.Media;
using SwarmUI.Text2Image;
using SwarmUI.Utils;

namespace FurkanGozukara.SwarmExtensions.MiniMaxH3Image;

/// <summary>The SECourses MiniMax H3 Image presets on SwarmUI's native MiniMax H3 Image workflow: MiniMax's official prompt
/// enhancer (SECoursesAudioTools SEH3ImageSwarmEnhance on a local Qwen3.5 9B), the enhancer's aspect ratio at the chosen
/// megapixels, @image1-@image16 prompt labels, seeded {a|b} choices and sequential prompt batches. The Task runs image to
/// image, inpaint and outpaint on the Init Image through the ComfyUI preset's own nodes.</summary>
public class MiniMaxH3ImageExtension : Extension
{
    private const string Feature = "secourses_h3_image";
    private const string SourceFeature = "secourses_h3_image_source";
    private const string EncodeHelper = "secourses_h3_image_encode";
    private const string PackHelper = "secourses_h3_image_pack";
    private const string KJFeature = "kjnodes_minimax_h3_prompt_weight";
    private const string InputError = "secourses_h3_image_input_error";
    private const string CompatId = "minimax-h3-image";
    private const string EnhancerDefault = "qwen3.5_9b_int8_convrot.safetensors";
    private const string FillLora = "minimax-h3-image-outpaint.safetensors";
    private const int MaxImages = 16;
    // Same choices as the ComfyUI presets' SEH3ImagePromptEnhance / SEH3ImageGalleryEncode, which validate them again.
    private static readonly List<string> EnhanceModes = ["On: official enhancer with reasoning (best)", "On: fast enhancer without reasoning", "Off: use my prompt exactly as written"];
    private static readonly List<string> SizeModes = ["Auto: enhancer picks the aspect ratio (edits keep image 1's shape) at these megapixels", "Exact: always use the width and height above"];
    // Same choices as SEH3ImageSource in SECoursesAudioTools.
    private static readonly List<string> Tasks = ["Create: text to image, or edit / combine the prompt images", "Image to image: remake the Init Image", "Inpaint: change the painted area of the Init Image", "Outpaint: add new borders to the Init Image"];
    private static T2IRegisteredParam<bool> Enabled, Zoom;
    private static T2IRegisteredParam<string> Task;
    private static T2IRegisteredParam<double> Strength;
    private static T2IRegisteredParam<int> Left, Top, Right, Bottom;
    private sealed class HeldImages
    {
        public Image Init, Mask;
        public List<Image> Prompt = [];
    }
    /// <summary>Images of a task run, kept out of Swarm's native init image and text encoder steps.</summary>
    private static readonly ConditionalWeakTable<T2IParamInput, HeldImages> Held = [];
    private static T2IRegisteredParam<string> Enhance, SizeMode, EnhancerModel, PromptList;
    private static T2IRegisteredParam<bool> KJEmptyImage;
    private static T2IRegisteredParam<double> KJStart, KJEnd;
    private static readonly Regex ReferenceAlias = new(@"(?<![\w@])@(?:image|img|picture|pic)(\d+)\b", RegexOptions.IgnoreCase);
    private static readonly Regex InitAlias = new(@"(?<![\w@])@init\b", RegexOptions.IgnoreCase);
    private static readonly Regex Choice = new(@"(?<!\\)\{([^{}]*\|[^{}]*)\}");

    public override void PopulateMetadata()
    {
        ExtensionAuthor = "Furkan Gozukara";
        Description = "MiniMax H3 Image presets: text to image, edits, image to image, inpaint and outpaint, MiniMax's official prompt enhancer run locally, the enhancer's aspect ratio at your megapixels, @image1-@image16 prompt images and sequential prompt batches, on SwarmUI's native MiniMax H3 Image workflow.";
        License = "MIT";
        Version = "1.2.1";
        ReadmeURL = "https://github.com/FurkanGozukara/SwarmUI_Premium_Extensions/tree/main/MiniMaxH3Image";
    }

    public override void OnPreInit()
    {
        ComfyUIBackendExtension.NodeToFeatureMap["SEH3ImageSwarmEnhance"] = Feature;
        ComfyUIBackendExtension.NodeToFeatureMap["SEH3ImageSwarmSource"] = SourceFeature;
        ComfyUIBackendExtension.NodeToFeatureMap["MiniMaxH3PromptWeight"] = KJFeature;
    }

    public override void OnInit()
    {
        T2IParamGroup group = new("MiniMax H3 Image", Open: true, OrderPriority: -4,
            Description: "Write your idea in any language; a few words are enough. Attach up to 16 images to the prompt to edit or combine them and call them @image1, @image2, ... (@image1 is the image that is edited). Seed, steps, CFG, Megapixels, aspect ratio, images and LoRAs still use the normal controls.");
        Enabled = T2IParamTypes.Register<bool>(new("MiniMax H3 Image Advanced", "Enable the SECourses MiniMax H3 Image tools: the official prompt enhancer, Auto aspect ratio, @image labels, {a|b} choices and prompt batches. Only applies to MiniMax H3 Image models.",
            "false", IgnoreIf: "false", Group: group, FeatureFlag: Feature, OrderPriority: -20));
        Task = T2IParamTypes.Register<string>(new("MiniMax H3 Image Task", "Create: text to image, or edit and combine the images attached to the prompt. The other tasks work on the Init Image: Image to image remakes it (see Strength), Inpaint changes only the painted area (open the Init Image's editor and paint a mask), Outpaint adds new picture around it (set the borders below). In the prompt @init is the Init Image; attached images stay @image1, @image2, ... and serve as references. The result of Inpaint and Outpaint keeps your photo's own pixels outside the area.",
            Tasks[0], GetValues: _ => Tasks, Group: group, FeatureFlag: Feature, DependNonDefault: Enabled.Type.ID, OrderPriority: -15));
        Strength = T2IParamTypes.Register<double>(new("MiniMax H3 Image Strength", "Image to image only: how far the result may move away from the Init Image. The model has 6 steps, so the value picks the first step: 0.5 keeps nearly everything, 0.67 keeps the layout, 0.83 keeps the rough composition, 1 follows the prompt freely. The light of the photo stays; for day to night use Create with the photo as an image.",
            "0.83", Min: 0.17, Max: 1, Step: 0.01, ViewType: ParamViewType.SLIDER, Group: group, FeatureFlag: Feature, DependNonDefault: Task.Type.ID, OrderPriority: -14.9));
        string side = "Outpaint only: new picture added on this side, in percent of the Init Image (50 = half its size).";
        Left = T2IParamTypes.Register<int>(new("MiniMax H3 Image Outpaint Left", side, "0", Min: 0, Max: 200, Step: 5, ViewType: ParamViewType.SLIDER, Group: group, FeatureFlag: Feature, DependNonDefault: Task.Type.ID, OrderPriority: -14.8));
        Top = T2IParamTypes.Register<int>(new("MiniMax H3 Image Outpaint Top", side, "0", Min: 0, Max: 200, Step: 5, ViewType: ParamViewType.SLIDER, Group: group, FeatureFlag: Feature, DependNonDefault: Task.Type.ID, OrderPriority: -14.7));
        Right = T2IParamTypes.Register<int>(new("MiniMax H3 Image Outpaint Right", side, "0", Min: 0, Max: 200, Step: 5, ViewType: ParamViewType.SLIDER, Group: group, FeatureFlag: Feature, DependNonDefault: Task.Type.ID, OrderPriority: -14.6));
        Bottom = T2IParamTypes.Register<int>(new("MiniMax H3 Image Outpaint Bottom", side, "0", Min: 0, Max: 200, Step: 5, ViewType: ParamViewType.SLIDER, Group: group, FeatureFlag: Feature, DependNonDefault: Task.Type.ID, OrderPriority: -14.5));
        Zoom = T2IParamTypes.Register<bool>(new("MiniMax H3 Image Inpaint Zoom", "Inpaint only: render the painted area and its surroundings at the full megapixels and put it back into the photo, for sharp detail in small areas. Off: the whole photo is rendered.",
            "true", Group: group, FeatureFlag: Feature, DependNonDefault: Task.Type.ID, OrderPriority: -14.4, IsAdvanced: true));
        Enhance = T2IParamTypes.Register<string>(new("MiniMax H3 Image Prompt Enhancer", "On (official, with reasoning): a local Qwen3.5 9B turns your idea into the detailed English caption MiniMax H3 Image was trained on, with MiniMax's official instructions, and picks the aspect ratio; with images it looks at them and writes the edit. About a minute on a fast GPU. Fast: the same without the reasoning, a few seconds and slightly less careful. Off: your prompt goes to the model exactly as written; use it for long captions you wrote yourself. The prompt the model received is saved in each image's metadata.",
            EnhanceModes[0], GetValues: _ => EnhanceModes, Group: group, FeatureFlag: Feature, DependNonDefault: Enabled.Type.ID, OrderPriority: -10));
        SizeMode = T2IParamTypes.Register<string>(new("MiniMax H3 Image Size", "Auto: the result keeps the pixel count of Width x Height (set with Megapixels) and takes the aspect ratio the enhancer chose; edits with the enhancer Off keep image 1's shape. Exact: always Width x Height.",
            SizeModes[0], GetValues: _ => SizeModes, Group: group, FeatureFlag: Feature, DependNonDefault: Enabled.Type.ID, OrderPriority: -9));
        EnhancerModel = T2IParamTypes.Register<string>(new("MiniMax H3 Image Enhancer Model", "The Qwen3.5 9B text encoder file that runs the enhancer (INT8 ConvRot in the MiniMax-H3 Core Bundle, W4A8 in the Low VRAM Bundle). It is loaded only while the enhancer is on.",
            EnhancerDefault, GetValues: EnhancerModels, Group: group, FeatureFlag: Feature, DependNonDefault: Enabled.Type.ID, OrderPriority: -8, IsAdvanced: true));
        KJEmptyImage = T2IParamTypes.Register<bool>(new("MiniMax H3 Image KJNodes Empty Image", "Text to image through KJNodes' MiniMax H3 Prompt Weight node in its 'text with empty image' mode: for the first part of the sampling the model also sees an empty black picture, which on many images gives cleaner skin, hands and fine detail. The composition differs from plain text to image, like a new seed. With prompt images attached the normal edit runs. Needs ComfyUI-KJNodes (13 November 2026 or newer) on the ComfyUI backend; our ComfyUI installer installs it.",
            "false", IgnoreIf: "false", Group: group, FeatureFlag: Feature, DependNonDefault: Enabled.Type.ID, OrderPriority: -7));
        KJStart = T2IParamTypes.Register<double>(new("MiniMax H3 Image Empty Image Start", "Start of the sampling range with the empty picture (KJNodes start_percent). Keep 0.",
            "0", Min: 0, Max: 1, Step: 0.05, Group: group, FeatureFlag: Feature, DependNonDefault: KJEmptyImage.Type.ID, OrderPriority: -6.9, IsAdvanced: true));
        KJEnd = T2IParamTypes.Register<double>(new("MiniMax H3 Image Empty Image End", "End of the sampling range with the empty picture (KJNodes end_percent). 0.25 = the first 2 of the 6 steps (KJNodes default).",
            "0.25", Min: 0, Max: 1, Step: 0.05, Group: group, FeatureFlag: Feature, DependNonDefault: KJEmptyImage.Type.ID, OrderPriority: -6.8, IsAdvanced: true));
        PromptList = T2IParamTypes.Register<string>(new("MiniMax H3 Image Prompt List", "Extra prompts for Generate prompt batch. Add prompts or import .txt files or a folder; each file is one complete prompt. The main prompt runs first, then the list, with the same captured settings and attached images.",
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
        // After the native encode (-8) and the empty latent (-9) exist, before the sampler.
        WorkflowGenerator.AddStep(ApplyEnhancer, -6.9);
        // Tasks on the Init Image: before the native init image (-9) and text encoder (-8) steps; restored before the save step (10).
        WorkflowGenerator.AddStep(HoldImages, -9.5);
        // Just after the native sampler (-5) exists: its first step follows the strength, its noise the pictures.
        WorkflowGenerator.AddStep(ApplyStartStep, -4.99);
        WorkflowGenerator.AddStep(ApplyNoiseSeed, -4.98);
        // After the VAE decode (1), before segments (5) and the save step (10).
        WorkflowGenerator.AddStep(ApplyFinish, 1.5);
        WorkflowGenerator.AddStep(RestoreImages, 9.9);
        ScriptFiles.Add("Assets/minimax_h3_image.js");
        StyleSheetFiles.Add("Assets/minimax_h3_image.css");
    }

    private static List<string> EnhancerModels(Session session)
    {
        List<string> models = Program.T2IModelSets["Clip"].ListModelNamesFor(session).Where(name => name.Contains("qwen3.5", StringComparison.OrdinalIgnoreCase)).ToList();
        if (!models.Contains(EnhancerDefault))
        {
            models.Insert(0, EnhancerDefault);
        }
        return models;
    }

    private static bool IsH3Image(T2IModel model) => model?.ModelClass?.CompatClass?.ID == CompatId;

    private static void PrepareInput(T2IParamInput input)
    {
        input.ExtraMeta.Remove(InputError);
        if (!input.Get(Enabled, false))
        {
            return;
        }
        if (!IsH3Image(input.Get(T2IParamTypes.Model)))
        {
            // Presets only change their own keys. A leftover switch must never affect another model.
            foreach (T2IParamType param in new[] { Task.Type, Strength.Type, Left.Type, Top.Type, Right.Type, Bottom.Type, Zoom.Type, Enhance.Type, SizeMode.Type, EnhancerModel.Type, PromptList.Type })
            {
                input.Remove(param);
            }
            input.Remove(Enabled);
            input.RequiredFlags.Remove(Feature);
            return;
        }
        try
        {
            int count = input.Get(T2IParamTypes.PromptImages, new List<Image>()).Count;
            int task = Math.Max(0, Tasks.IndexOf(input.Get(Task, Tasks[0])));
            if (count + (task > 0 ? 1 : 0) > MaxImages)
            {
                throw new SwarmUserErrorException($"MiniMax H3 Image takes at most {MaxImages} images{(task > 0 ? ", the Init Image included" : "")}. Remove the extra attachments.");
            }
            string taskName = Tasks[task].Split(':')[0];
            if (task > 0 && !input.TryGet(T2IParamTypes.InitImage, out Image _))
            {
                throw new SwarmUserErrorException($"The task '{taskName}' needs an Init Image: add your photo there, or set MiniMax H3 Image Task to Create.");
            }
            if (task == 2 && !input.TryGet(T2IParamTypes.MaskImage, out Image _))
            {
                throw new SwarmUserErrorException("Inpaint needs a mask: open the Init Image in the image editor, paint the area to change on a mask layer and generate.");
            }
            if (task == 3 && input.Get(Left, 0) + input.Get(Top, 0) + input.Get(Right, 0) + input.Get(Bottom, 0) <= 0)
            {
                throw new SwarmUserErrorException("Outpaint needs a border: set how much to add on the left, top, right or bottom.");
            }
            if (input.Get(T2IParamTypes.PromptVideos, new List<VideoFile>()).Count > 0 || input.Get(T2IParamTypes.PromptAudios, new List<AudioFile>()).Count > 0)
            {
                throw new SwarmUserErrorException("MiniMax H3 Image takes image attachments only. Remove the video and audio attachments.");
            }
            string prompt = input.Get(T2IParamTypes.Prompt, "");
            foreach (Match match in ReferenceAlias.Matches(prompt))
            {
                if (!int.TryParse(match.Groups[1].Value, out int number) || number < 1 || number > count)
                {
                    throw new SwarmUserErrorException($"{match.Value} has no matching prompt image. Update the prompt after removing or reordering attachments.");
                }
            }
            if (task == 0 && InitAlias.IsMatch(prompt))
            {
                throw new SwarmUserErrorException("@init is the Init Image of the tasks Image to image, Inpaint and Outpaint. Choose one of them, or use @image1 for an attached image.");
            }
            // Swarm resolves these with its seeded wildcard RNG during normal prompt preprocessing.
            while (Choice.IsMatch(prompt))
            {
                prompt = Choice.Replace(prompt, match => $"<random:{match.Groups[1].Value}>");
            }
            input.Set(T2IParamTypes.Prompt, prompt);
        }
        catch (SwarmUserErrorException ex)
        {
            input.ExtraMeta[InputError] = ex.Message;
        }
    }

    /// <summary>SEH3ImageSwarmEnhance reads the native encode's prompt and prompt images; its prompt replaces that text, its size the
    /// empty latent's, and the prompt is saved in the image metadata.</summary>
    private static void ApplyEnhancer(WorkflowGenerator g)
    {
        if (!g.UserInput.Get(Enabled, false) || !g.IsMiniMaxH3Image())
        {
            return;
        }
        if (!g.Features.Contains(Feature))
        {
            throw new SwarmUserErrorException("The MiniMax H3 Image presets need the updated SECoursesAudioTools nodes on the ComfyUI backend. Run Windows_Install_or_Update_SwarmUI.bat and restart SwarmUI.");
        }
        if (Held.TryGetValue(g.UserInput, out HeldImages held))
        {
            ApplyTask(g, held);
            return;
        }
        JObject encoder = g.Workflow["6"] as JObject;
        string type = encoder?.Value<string>("class_type");
        string field = type == "CLIPTextEncode" ? "text" : type == "SwarmTextEncodeAdvanced" ? "prompt" : null;
        if (field is null || encoder["inputs"]?[field]?.Type != JTokenType.String)
        {
            throw new SwarmUserErrorException("The MiniMax H3 Image presets need a normal main prompt. Disable regional prompts, segments and custom workflows, or turn MiniMax H3 Image Advanced off.");
        }
        string enhance = g.UserInput.Get(Enhance, EnhanceModes[0]);
        JObject inputs = new()
        {
            ["prompt"] = encoder["inputs"][field].DeepClone(),
            ["enhance"] = enhance,
            ["seed"] = g.UserInput.Get(T2IParamTypes.Seed, 0),
            ["width"] = g.UserInput.GetImageWidth(),
            ["height"] = g.UserInput.GetImageHeight(),
            ["size_mode"] = g.UserInput.Get(SizeMode, SizeModes[0])
        };
        if (encoder["inputs"]["minimax_refs"] is JArray refs)
        {
            inputs["minimax_refs"] = refs.DeepClone();
        }
        AddEnhancerModel(g, inputs);
        string node = g.CreateNode("SEH3ImageSwarmEnhance", inputs);
        encoder["inputs"][field] = WorkflowGenerator.NodePath(node, 0);
        // KJNodes empty image (text to image only): KJNodes' MiniMax H3 Prompt Weight replaces the positive conditioning
        // and the model; with prompt images the native edit conditioning stays.
        if (g.UserInput.Get(KJEmptyImage, false) && encoder["inputs"]["minimax_refs"] is null)
        {
            if (!g.Features.Contains(KJFeature))
            {
                throw new SwarmUserErrorException("The MiniMax H3 Image KJNodes Empty Image preset needs ComfyUI-KJNodes (13 November 2026 or newer) on the ComfyUI backend. Run Windows_Install_Or_Update_ComfyUI.bat and restart SwarmUI.");
            }
            string kj = g.CreateNode("MiniMaxH3PromptWeight", new JObject()
            {
                ["model"] = g.CurrentModel.Path,
                ["clip"] = encoder["inputs"]["clip"].DeepClone(),
                ["text"] = WorkflowGenerator.NodePath(node, 0),
                ["strength"] = 1.0,
                ["width"] = WorkflowGenerator.NodePath(node, 1),
                ["height"] = WorkflowGenerator.NodePath(node, 2),
                ["mode"] = "text with empty image",
                ["mode.start_percent"] = g.UserInput.Get(KJStart, 0.0),
                ["mode.end_percent"] = g.UserInput.Get(KJEnd, 0.25)
            });
            g.CurrentModel = g.CurrentModel.WithPath([kj, 0]);
            g.FinalPrompt = [kj, 1];
        }
        // An init image (image to image) keeps its own size: only the native empty latent follows the enhancer.
        foreach (JProperty latent in g.Workflow.Properties().Where(p => p.Value.Value<string>("class_type") == "SwarmEmptyMiniMaxH3ImageLatent"))
        {
            latent.Value["inputs"]["width"] = WorkflowGenerator.NodePath(node, 1);
            latent.Value["inputs"]["height"] = WorkflowGenerator.NodePath(node, 2);
        }
        g.CreateNode("SwarmAddSaveMetadataWS", new JObject()
        {
            ["key"] = "h3_image_prompt_received",
            ["value"] = WorkflowGenerator.NodePath(node, 0)
        });
    }
    private static void AddEnhancerModel(WorkflowGenerator g, JObject inputs)
    {
        if (inputs.Value<string>("enhance") != EnhanceModes[2])
        {
            string loader = g.CreateNode("CLIPLoader", new JObject()
            {
                ["clip_name"] = g.UserInput.Get(EnhancerModel, EnhancerDefault),
                ["type"] = "minimax",
                ["device"] = "default"
            });
            inputs["enhancer_clip"] = WorkflowGenerator.NodePath(loader, 0);
        }
    }

    private static void HoldImages(WorkflowGenerator g)
    {
        if (!g.UserInput.Get(Enabled, false) || !g.IsMiniMaxH3Image() || Tasks.IndexOf(g.UserInput.Get(Task, Tasks[0])) <= 0)
        {
            return;
        }
        HeldImages held = new() { Init = g.UserInput.Get(T2IParamTypes.InitImage), Mask = g.UserInput.Get(T2IParamTypes.MaskImage), Prompt = g.UserInput.Get(T2IParamTypes.PromptImages, []) };
        Held.AddOrUpdate(g.UserInput, held);
        g.UserInput.Remove(T2IParamTypes.InitImage);
        g.UserInput.Remove(T2IParamTypes.MaskImage);
        g.UserInput.Remove(T2IParamTypes.PromptImages);
    }

    private static void RestoreImages(WorkflowGenerator g)
    {
        if (!Held.TryGetValue(g.UserInput, out HeldImages held))
        {
            return;
        }
        g.UserInput.Set(T2IParamTypes.InitImage, held.Init);
        if (held.Mask is not null)
        {
            g.UserInput.Set(T2IParamTypes.MaskImage, held.Mask);
        }
        if (held.Prompt.Count > 0)
        {
            g.UserInput.Set(T2IParamTypes.PromptImages, held.Prompt);
        }
        Held.Remove(g.UserInput);
    }

    /// <summary>Image to image, inpaint and outpaint: the ComfyUI preset's nodes (source photo, prompt enhancer, gallery encode) on
    /// the native text encoder and VAE; their conditioning and latent feed the native sampler.</summary>
    private static void ApplyTask(WorkflowGenerator g, HeldImages held)
    {
        if (!g.Features.Contains(SourceFeature))
        {
            throw new SwarmUserErrorException("Image to image, Inpaint and Outpaint need the newest SECoursesAudioTools nodes on the ComfyUI backend. Run Windows_Install_or_Update_SwarmUI.bat and restart SwarmUI.");
        }
        int width = g.UserInput.GetImageWidth(), height = g.UserInput.GetImageHeight(), task = Tasks.IndexOf(g.UserInput.Get(Task, Tasks[0]));
        string source = g.CreateNode("SEH3ImageSwarmSource", new JObject()
        {
            ["prompt"] = new PromptRegion(g.UserInput.Get(T2IParamTypes.Prompt, "")).GlobalPrompt,
            ["references_json"] = new JArray(held.Prompt.Select(image => image.AsBase64)).ToString(Formatting.None),
            ["init_base64"] = held.Init.AsBase64,
            ["mask_base64"] = held.Mask?.AsBase64 ?? "",
            ["task"] = task,
            ["strength"] = g.UserInput.Get(Strength, 0.83),
            ["left"] = g.UserInput.Get(Left, 0),
            ["top"] = g.UserInput.Get(Top, 0),
            ["right"] = g.UserInput.Get(Right, 0),
            ["bottom"] = g.UserInput.Get(Bottom, 0),
            ["zoom_to_painted_area"] = g.UserInput.Get(Zoom, true),
            ["width"] = width,
            ["height"] = height
        });
        JObject enhanceInputs = new()
        {
            ["references"] = WorkflowGenerator.NodePath(source, 0),
            ["enhance"] = g.UserInput.Get(Enhance, EnhanceModes[0]),
            ["seed"] = g.UserInput.Get(T2IParamTypes.Seed, 0)
        };
        AddEnhancerModel(g, enhanceInputs);
        string prepared = g.CreateNode("SEH3ImagePromptEnhance", enhanceInputs);
        string encode = g.CreateNode("SEH3ImageGalleryEncode", new JObject()
        {
            ["clip"] = g.CurrentTextEnc.Path,
            ["vae"] = g.CurrentVae.Path,
            ["references"] = WorkflowGenerator.NodePath(prepared, 0),
            ["width"] = width,
            ["height"] = height,
            ["size_mode"] = SizeModes[0],
            ["batch_size"] = g.UserInput.Get(T2IParamTypes.BatchSize, 1)
        });
        g.FinalPrompt = [encode, 0];
        g.CurrentMedia = g.CurrentMedia.WithPath([encode, 1]);
        if (task > 1)
        {
            // Inpaint and outpaint: the outpaint LoRA fills the gray area, on top of the LoRAs chosen in the UI.
            if (!Program.T2IModelSets.TryGetValue("LoRA", out T2IModelHandler loras) || !loras.Models.TryGetValue(FillLora, out T2IModel lora))
            {
                throw new SwarmUserErrorException($"Inpaint and Outpaint need {FillLora} in your LoRA folder. Download the MiniMax H3 Image Core Bundle with the SECourses model downloader, then refresh the model list.");
            }
            string filled = g.CreateNode("SEH3ImageFillLora", new JObject()
            {
                ["model"] = g.CurrentModel.Path,
                ["references"] = WorkflowGenerator.NodePath(source, 0),
                ["lora_name"] = lora.ToString(g.ModelFolderFormat),
                ["strength"] = 1.0
            });
            g.CurrentModel = g.CurrentModel.WithPath([filled, 0]);
        }
        g.NodeHelpers[EncodeHelper] = encode;
        g.NodeHelpers[PackHelper] = source;
        g.CreateNode("SwarmAddSaveMetadataWS", new JObject()
        {
            ["key"] = "h3_image_prompt_received",
            ["value"] = WorkflowGenerator.NodePath(prepared, 1)
        });
    }

    private static void ApplyStartStep(WorkflowGenerator g)
    {
        if (!g.NodeHelpers.TryGetValue(EncodeHelper, out string encode))
        {
            return;
        }
        int steps = g.UserInput.Get(T2IParamTypes.Steps, 6), start = 0;
        if (g.UserInput.Get(Task, Tasks[0]) == Tasks[1])
        {
            start = Math.Clamp((int)Math.Round(steps * (1 - g.UserInput.Get(Strength, 0.83))), 0, Math.Max(0, steps - 1));
        }
        foreach (JProperty node in g.Workflow.Properties().Where(p => p.Value["inputs"]?["latent_image"] is JArray latent && $"{latent[0]}" == encode))
        {
            node.Value["inputs"]["start_at_step"] = start; // a number, not a link: SwarmUI's cleanup step compares it with the steps
        }
    }

    /// <summary>A picture edited with the seed that made it starts from its own noise and comes out burnt (harsh, posterized).
    /// With pictures the sampler's seed therefore moves by a number taken from them, as in SEH3ImagePromptEnhance: the same seed
    /// and pictures still repeat. Text to image keeps its seed.</summary>
    private static void ApplyNoiseSeed(WorkflowGenerator g)
    {
        if (!g.UserInput.Get(Enabled, false) || !g.IsMiniMaxH3Image())
        {
            return;
        }
        List<Image> pictures = [.. g.UserInput.Get(T2IParamTypes.PromptImages, [])];
        if (Held.TryGetValue(g.UserInput, out HeldImages held))
        {
            pictures = [held.Init, .. held.Prompt];
        }
        if (pictures.Count == 0)
        {
            return;
        }
        long offset = 1 + (long)BitConverter.ToUInt32(SHA256.HashData([.. pictures.SelectMany(picture => SHA256.HashData(picture.RawData))]));
        foreach (JProperty node in g.Workflow.Properties().Where(p => p.Value["inputs"]?["noise_seed"]?.Type == JTokenType.Integer))
        {
            node.Value["inputs"]["noise_seed"] = node.Value["inputs"].Value<long>("noise_seed") + offset;
        }
    }

    /// <summary>Inpaint and outpaint: the new area blended into the photo at the photo's own size.</summary>
    private static void ApplyFinish(WorkflowGenerator g)
    {
        if (!g.NodeHelpers.TryGetValue(PackHelper, out string source) || g.CurrentMedia?.DataType != WGNodeData.DT_IMAGE)
        {
            return;
        }
        string finish = g.CreateNode("SEH3ImageFinish", new JObject()
        {
            ["images"] = g.CurrentMedia.Path,
            ["references"] = WorkflowGenerator.NodePath(source, 0)
        });
        g.CurrentMedia = g.CurrentMedia.WithPath([finish, 0]);
    }
}
