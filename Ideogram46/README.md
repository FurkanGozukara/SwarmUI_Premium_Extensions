# Ideogram 4.6

Ideogram 4.6 dev in SwarmUI, the way ComfyUI's official Ideogram 4.6 workflow runs it. SwarmUI loads Ideogram 4.6
checkpoints as Ideogram 4 (text encoder, Flux.2 VAE, LoRAs, Megapixels, `<bbox>` regions) and has supported 4.6 natively
since December 10, 2026: the 4.6 sigma schedule, prompt images as reference latents and Ideogram's snapback. This
extension adds what the native path does not have: the official magic prompt, edits returned at image 1's shape and
size, the 20,480-token reference budget, adjustable snapback, prompt batches and the INT8 text encoder default. It uses
the SECoursesAudioTools Ideogram 4.6 nodes on the ComfyUI backend (`SEIdeogram46SwarmInputs`, `SEIdeogram46Prompt`,
`SEIdeogram46Encode`, `SEIdeogram46Snapback`, the same nodes as the SECourses ComfyUI preset).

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

## Native Ideogram 4.6 in SwarmUI

Since December 10, 2026 (SwarmUI commit 87076abb) SwarmUI runs Ideogram 4.6 natively: with the scheduler **Ideogram 4
Default** its own sampler uses the 4.6 sigma schedule (mu 1.25, std 2.25, alpha 0.25), prompt images become reference
latents, and Ideogram's snapback runs on edits. The SwarmUI installer updates SwarmUI to it.

- **Ideogram 4.6 Advanced on** (the presets): the extension writes the prompt (magic prompt), encodes the reference
  images and runs the snapback, and SwarmUI's native reference latents and snapback are skipped, so nothing runs twice.
  SwarmUI's own sampler does the sampling, so variation seed and live step previews work.
- **Ideogram 4.6 Advanced off**: SwarmUI's native path runs alone, with no magic prompt, and edits come back at Width x
  Height instead of the photo's size.

On a SwarmUI older than that commit the extension supplies the 4.6 sigmas itself: it replaces the main sampler node in
place by ComfyUI's `Ideogram4Scheduler(steps, width, height, mu 1.25, std 2.25, alpha 0.25)` + `KSamplerSelect` +
`BasicGuider` (CFG 1; `CFGGuider` with the negative prompt above CFG 1) + `RandomNoise` + `SamplerCustomAdvanced`, like
the official graph, for every Ideogram 4.6 generation (variation seed and live step previews do not apply there). It
checks SwarmUI's sampler at startup, so updating SwarmUI and restarting switches to the native sampler.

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

December 10, 2026: SwarmUI 0.9.8.4 at 87076abb (native Ideogram 4.6), updated with the SwarmUI installer, the same
extension and models, one RTX A6000 48 GB, both Ideogram 46 presets applied from the Presets tab in the browser:

- With Ideogram 4.6 Advanced on, the generated graph has SwarmUI's own sampler (scheduler Ideogram 4 Default, the same
  sigmas as `Ideogram4Scheduler` with 1.25 / 2.25 / 0.25) and only the extension's prompt, references and snapback: no
  native `ReferenceLatent` or `Ideogram46Snapback`. With it off, only SwarmUI's native path.
- Text to image at 2048 x 2048: the headline and the second line spelled correctly.
- Edit with Add Image (token meter 16.3k / 20.5k): the result is 4438 x 6588, the photo's own size; only the jacket
  changed (75% of the pixels are identical to the photo).
- Reuse Parameters on the text to image result, then Generate: 2048 x 2048, the same image pixel for pixel.
