# Ideogram 4.6

Ideogram 4.6 dev in SwarmUI, the way ComfyUI's official Ideogram 4.6 workflow runs it, until SwarmUI supports 4.6 itself.
SwarmUI already loads Ideogram 4.6 checkpoints as Ideogram 4 (text encoder, Flux.2 VAE, LoRAs, Megapixels, `<bbox>`
regions); this extension adds what 4.6 needs on top: the official magic prompt, prompt images as reference latents
(image editing), the 4.6 sigma schedule, the snapback and prompt batches. It uses the SECoursesAudioTools Ideogram 4.6
nodes on the ComfyUI backend (`SEIdeogram46SwarmInputs`, `SEIdeogram46Prompt`, `SEIdeogram46Encode`,
`SEIdeogram46Snapback`, the same nodes as the SECourses ComfyUI preset) and ComfyUI's native `Ideogram4Scheduler`.

Install/update using the SwarmUI installer (`Windows_Install_or_Update_SwarmUI.bat`), then restart SwarmUI. The ComfyUI
backend needs SECoursesAudioTools with `ideogram46_nodes.py` and a ComfyUI with native Ideogram 4.6 (`Ideogram4Scheduler`
with `alpha`, `Ideogram46MagicPrompt`, `Ideogram46Snapback`). No core code changed.

## How to enable

Select an Ideogram 4.6 model, then turn on **Ideogram 4.6 Advanced** in the **Ideogram 4.6** group (or apply an
Ideogram 46 preset). SwarmUI classes 4.6 checkpoints as Ideogram 4; the extension tells 4.6 apart by the model's
`ref_latent_proj.weight` tensor on the server and by the file name (`Ideogram_4.6_...`, `ideogram_4.6_...`) in the
browser. Ideogram 4.0 models and every other model are not changed: a switch left on by a preset is removed for them,
in the browser and on the server.

Official recipe (the presets use it): 12 steps, sampler Euler, **CFG 1**, scheduler **Ideogram 4 Default**, 4 MP
(2048 x 2048). Seed, steps, CFG, sampler, Megapixels, aspect ratio, batch size and LoRAs still use the normal controls.

## Options

- **Ideogram 4.6 Magic Prompt** (default On): Ideogram's magic prompt, Qwen3-VL 8B with the official LoRA
  `qwen3vl_8b_ideogram_4.6_magic_prompt_lora_bf16`, turns your idea, in any language, into the JSON caption Ideogram
  4.6 was trained on; with prompt images it looks at them and writes the edit instruction caption. Off: your text goes
  to the model as written (for long captions written with the downloader's Ideogram 4.6 LLM guide). A prompt that is a
  JSON object is always used as written, in the official key order. The prompt the model received is saved in each
  image's metadata as `ideogram46_caption`.
- **Ideogram 4.6 Edit Size** (default Auto): the result size of an edit. Auto keeps image 1's shape at the pixel count
  of Width x Height; Original keeps image 1's own size like Ideogram's pipeline (up to 4096 x 4096); Exact always uses
  Width x Height. Text to image always uses Width x Height. Image metadata lists the Width and Height you set; the
  image itself has the final size.
- **Ideogram 4.6 Reference Size** (default Original): Original encodes each prompt image at its own size like
  Ideogram's pipeline (each at most 4096 x 4096, one reference token per 32 x 32 pixels, 20,480 tokens for all images
  together; larger sets are scaled down together). Match scales images larger than the result to its size, faster for
  big photos.
- **Ideogram 4.6 Snapback** (default on): for edits, pixels the edit did not change are copied back from image 1, so
  faces, text and background stay exactly as they were; edits made at image 1's shape come back at its exact size.
  Turn it off for restyles and multi-image compositions. Advanced: **Snapback Threshold** 15, **Blur** 8, **Feather**
  60, **Shade Match** on (the official values).
- **Ideogram 4.6 Magic Prompt Max Length** (advanced, 8192): token limit of the magic prompt's answer.
- **Ideogram 4.6 Prompt List**: prompt batches (below).

## Images and prompting

Attach images to the prompt (the SECourses prompt media toolbar or drag and drop) to edit or combine them. `@image1`,
`@image2`, ... follow attachment order and become Ideogram's "image 1", "image 2"; `@image1` is the image that is
edited. A reference to a missing image and video or audio attachments stop with a message. With the MiniMax H3
References extension installed, the token meter under the prompt shows the reference tokens of the attached images
against the 20,480-token budget and the result size.

- `{red|blue}` makes a choice that follows the seed; a fixed seed repeats the same caption.
- `(word:1.2)` weights are removed: Qwen3-VL would read them as text.
- `<bbox[x1,y1,x2,y2]:description>` (SwarmUI's region tool, "JSON Bounding Box Elements") becomes an Ideogram element.

## 4.6 sigmas and native support

SwarmUI's sampler computes Ideogram 4.0 sigmas for every Ideogram 4 model. For Ideogram 4.6 models with the scheduler
**Ideogram 4 Default** the extension replaces the main sampler node in place by ComfyUI's `Ideogram4Scheduler(steps,
width, height, mu 1.25, std 2.25, alpha 0.25)` + `KSamplerSelect` + `BasicGuider` (CFG 1; `CFGGuider` with the
negative prompt above CFG 1) + `RandomNoise` + `SamplerCustomAdvanced`, like the official graph. This applies to every
Ideogram 4.6 generation, also with the switch off. SwarmUI-only sampler features (variation seed, live step previews)
do not apply while it is replaced; a refiner stage keeps SwarmUI's sampler.

**When SwarmUI supports Ideogram 4.6 natively** (upstream PR 1615 adds the 4.6 sigmas to
`src/BuiltinExtensions/ComfyUIBackend/ExtraNodes/SwarmComfyCommon/SwarmKSampler.py`), the extension sees `Ideogram46`
in that file at startup and stops replacing the sampler: SwarmUI's own sampler then runs with the extension's
conditioning, references and snapback. Nothing to change on your side; update SwarmUI and restart.

## Text encoder

For Ideogram 4.6 models with no **Qwen Model** set, SwarmUI uses `qwen3vl_8b_int8_convrot` (Ideogram 4.6's INT8 ConvRot
Qwen3-VL 8B, the same file as Qwen Image 2.1's) when it is in `Models/text_encoders`, instead of downloading Ideogram 4's
FP8 `qwen3vl_8b`. The magic prompt LoRA must be in `Models/Lora`; without it the magic prompt stops with "Download the
Ideogram 4.6 Core Bundle".

## Prompt batches

Use **Add prompt**, import multiple `.txt` files, or import a folder. Each text file is one complete prompt, JSON
captions included. **Generate prompt batch** runs the main prompt and then the extra prompts sequentially with the same
captured settings and attached images. **Stop after current** stops submission of further prompts. The ordinary
Generate button still generates only the main prompt.

## Models

Ideogram 4.6 Core Bundle in the SECourses model downloader: `Ideogram_4.6_Dev_INT8_ConvRot` (diffusion_models),
`qwen3vl_8b_int8_convrot` (text_encoders), `qwen3vl_8b_ideogram_4.6_magic_prompt_lora_bf16` (Lora) and
`Flux/flux2-vae` (VAE).

## Validation

December 9, 2026: SwarmUI 0.9.8.4 (df0e16da), ComfyUI v0.48.0 (96489a738) with SECoursesAudioTools' Ideogram 4.6
nodes, one RTX A6000 48 GB, `Ideogram_4.6_Dev_INT8_ConvRot` with `qwen3vl_8b_int8_convrot`, 12 steps, CFG 1, seed
261209, run in the browser:

- Text to image at 2048 x 2048, magic prompt On: a game poster with the title spelled correctly; the JSON caption the
  magic prompt wrote is in the image metadata.
- Magic prompt Off: the prompt is used as written; `{OAT|HONEY}` resolved by the seed, chalkboard text exact.
- A JSON caption with the magic prompt On is used as written (brand name on the product spelled correctly).
- One-image edit of a 1667 x 2500 photo (Auto, Snapback on): the result is 1667 x 2500, only the jacket changed
  (72% of the pixels are identical to the photo).
- Two-image edit (person + watch, 15,900 reference tokens, Snapback off): the watch from image 2 on the person's wrist.
- Prompt batch of 2 at 1024 x 1024: both prompts generated in order with the same settings.
- A LoRA in SwarmUI's LoRA list still applies to the 4.6 model (same caption, changed image).
- Ideogram 4.0 and FLUX 3 Klein: the group and the token meter estimate are hidden, and for the six Ideogram 4 and
  FLUX 3 Klein Advanced presets the generated ComfyUI graph is identical with every Ideogram 4.6 option left on.
