# MiniMax H3 References SwarmUI Extension

Furkan Gozukara's SwarmUI integration for the official ComfyUI MiniMax H3
`MiniMaxH3ReferenceToVideo` node.

## Preset cards with an empty Init Image (1.30.2)

Many presets save an empty Init Image. Direct Apply uses it to clear a leftover image from the page. Selecting the preset's card
instead failed with "Something went wrong while generating images" (server log: `Value cannot be empty. (Parameter 'data')`),
because SwarmUI applies a selected card on the server, after the values of the page, and read the empty text as a file.

- An empty image, audio or video field of a preset now means "nothing to set": your own Init Image stays, and without one nothing
  is set. This also covers `<preset:name>` in the prompt, Grid Generator and API requests with `presets`.
- The box of such a field is no longer dimmed and marked as overridden while the card is selected.
- Direct Apply still clears a leftover Init Image. A selected card leaves it in place; the presets for references ask you to
  remove it.
- Presets that contain a real file, and every request without an empty media field, work exactly as before.

## Long videos with references: `<extend:frames>` (1.30.0, 1.30.1)

One generation can now make a reference video of any number of parts. Write the first part, then `<extend:243>` and what
happens next, as often as needed:

```
<Subject 1> is the chef in @image1. <Subject 2> is the barista in @image2. The chef stirs a pot, the barista walks in.
<extend:243>
<Subject 1> is the chef in @image1. <Subject 2> is the barista in @image2. The barista puts two cups down, the chef smiles.
```

- **Leave Video Extend Model empty** (its group off). Every part is then rendered by the same Ref2VA model, LoRAs, sampler and
  references as the first part, so every MiniMax H3 reference preset works as it is. With a Video Extend Model chosen,
  SwarmUI's own Extend Video runs as before (FL2VA, no references).
- The number is the part's length on MiniMax H3's 17k+5 grid: 124 = 5 s, 243 = 10 s, 362 = 15 s. Text2Video Frames is
  the length of the first part.
- Each part continues from the last 22 frames of the part before and their sound (`MiniMaxH3AddGuide`). These repeated
  frames are cut from the picture and the sound, so 243 + 243 + 243 frames give 685 frames (28.5 s) with equally long sound.
  Video Extend Frame Overlap can be 5, 22, 39 or 56; any other value means 22.
- `@image1`, `@video1` and `@audio1` work in every part. An `<extend:>` without text repeats the prompt before it.
- MiniMax H3 often renders the first new frame of a continued part brighter than its neighbours (a one-frame flash,
  strongest at small sizes). ComfyUI's `ColorTransfer` gives that one frame the average colours of the frames around it.
- **1.30.1:** the sound of a part fades into the next one over 50 ms of the repeated sound (bundled node
  `SwarmMiniMaxH3JoinSound`). In 1.30.0 a join in the middle of a loud sound, eg a laugh, clicked.
- The first part is also saved as its own video, like SwarmUI's Extend Video does. Output Intermediate Images saves every part.
- Runs on ComfyUI, also with MiniMax H3 Use Tela Engine on (Tela renders one part per generation).
- Not together with Image To Video, Init Audio, Genjutsu, Video Face Inpainting, MiniMax H3 Upscale, Fast Motion Fix and Save
  Before After Compare; the message names the one to turn off. A finished video in Init Image cannot be continued with
  references.
- Before 1.30.0 the first part's prompt also contained the text of all `<extend:>` parts.

## Tela 0.5.21 (1.29.0, 1.29.1)

The Tela engine is now 0.5.21 (updated SECoursesAudioTools nodes). With **MiniMax H3 Use Tela Engine** on:

- **Samplers:** res_multistep (SwarmUI's MiniMax H3 default), res_2s, euler_ancestral, er_sde, dpmpp_2m, dpmpp_2m_sde and
  dpmpp_3m_sde now run as themselves on Tela (their `_gpu` variants as the plain sampler); until now every sampler but
  Euler and LCM ran as Euler.
- Tela installs in the build that matches the NVIDIA driver: CUDA 13 (driver R580 or newer) or CUDA 12.8. It brings its
  own CUDA files, so the CUDA toolkit installed on the PC does not matter.
- FastH3 Omni checkpoints still run on ComfyUI: Tela 0.5.21 loads them, but in blind A/B tests it rendered them below
  ComfyUI's quality (teeth, lip motion, texture), while MiniMax H3 itself stayed close.
- **1.29.1:** generations with reference videos run on ComfyUI. Tela takes a reference video as the clip to render
  again: with one about as long as the output it repeats that video almost as it is instead of building the prompt's new
  scene from it (Tela 0.4.7 and 0.5.21, one and two videos; ComfyUI makes the new scene). 1.29.0 sent several videos to
  Tela and 1.28.0 sent one.

## Dialogue helper (1.28.0)

While a MiniMax H3 model is selected (or a MiniMax H3 Video Model in Image To Video), the prompt toolbar shows
**💬 Dialogue**. It opens the fields of the ComfyUI **Dialogue Line Builder - MiniMax H3** node (`SECoursesH3DialoguePrompt`,
FoleyExtension `director_dialogue.py`): line (wrap a word in `*asterisks*` to stress it), delivery, character, scene, sound
effects, language (the 11 languages MiniMax H3 documents as stable), voice source (AI voice from the description, or the
`@audio1` / `@audio2` attachment as a voice-timbre reference), look source (`@image1`-`@image4`), speaker mode (on camera or
off-screen voice-over), an optional second speaker with the same fields, camera, prompt format and extra text. A live
preview shows the exact prompt, the format, each speaker and the estimated speech time; **Write To Prompt** replaces the
prompt with it, and the checkbox beside it also sets Text2Video Frames (Video Frames in Image To Video) to the suggested
length on MiniMax H3's 17k+5 grid (eg 5 s = 124, 5.5 s = 141, 6 s = 158). Without `@` citations the prompt has the three text-only fields;
with `@audio` / `@image` citations it has the six Ref2VA sections (turn MiniMax H3 References on and attach the files).

The builder in `Assets/minimax_h3_prompt_references.js` is a line-for-line port of the node's `build_dialogue_prompt`, so the
same inputs give the same prompt in ComfyUI and SwarmUI. `tests/DialogueParity` (repository root) proves it:
`make_fixtures.py <FoleyExtension path>` writes the node's output for 16 cases (one speaker, two speakers, voice-over,
`@audio1` voice, `@image1` look, Japanese, Spanish, Arabic, error texts, ...) and `node dialogue_parity.test.mjs` runs the
shipped JavaScript on them and compares the prompt, preview, suggested seconds and frame count. Change both together.

## MiniMax H3 Director (1.27.0)

The new **MiniMax H3 Director** group (closed by default, after the Mouth Pass) brings the finishing passes of the
SECourses ComfyUI MiniMax H3 Director preset to SwarmUI. Every option is off by default, and the workflow does not change
while they are off. They work on MiniMax H3 text, reference, Init Audio and Image To Video (MiniMax H3 Video Model, also
Continue From Last Video Frames) generations.

- **MiniMax H3 Upscale**: after the main sampler, `LatentUpscaleModelLoader` + `MiniMaxH3LatentUpscaleWithModel`
  enlarge the video latent to **MiniMax H3 Upscale Long Side** (default 1920, aspect kept, multiples of 32),
  `MiniMaxH3FaceAudioLock` keeps the stage-1 audio exactly, and a short re-render (`BasicGuider`, `KSamplerSelect` lcm,
  `ManualSigmas` `0.8, 0.571429, 0.333333, 0.0`, `SamplerCustomAdvanced`) adds detail at the new size. The prompt and
  reference conditioning is reused; first/last-frame keyframes and frame guides (they are encoded at the video size) are
  encoded again at the new size, from the init image before SwarmUI resized it. Needs
  `minimax_h3_latent_upscaler_3d_conv_v1_bf16.safetensors` in Models/latent_upscale_models.
- **MiniMax H3 Fast Motion Fix**: `MiniMaxH3FastMotionRerender` (ComfyUI-TeaCache) replaces the decode: the fast spans
  are slowed down, re-rendered and returned to real time. With Upscale on it renders at the upscale size and replaces the
  upscale pass, with less fine detail than Upscale alone. Quality, audio choice and the detection method are options. With
  Init Audio the init audio stays the soundtrack. Switch it on only when big fast moves smear (a spinning staff, swings,
  sports); small fast details may not improve, so compare with it off at the same seed.
- **MiniMax H3 Upscale Seed** (default 11; -1 = the main Seed of each image), **Sampler** (lcm) and **Sigmas** are shared
  by both passes.
- Finishing (`SECoursesH3DirectorFinish`, FoleyExtension) on the final frames, after the mouth pass and SwarmUI's trim
  and frame interpolation, before the final save: **RTX Upscale** (scale, quality; needs an NVIDIA RTX GPU, and the nvidia-vfx package installs
  itself into the backend Python on first RTX use, Python 3.12 or newer), **Anime Cadence** (mode, pick),
  **Smooth FPS** (target FPS; the saved video gets the new frame rate), **Save First Last Frames** (PNG, also shown with
  the result), **Save Prompt Text**, and **Save Before After Compare** (`SECoursesCompareVideo`, saved as a second video:
  the first-stage video next to the finished one).
- Refused with a clear message: Upscale / Fast Motion Fix with Long Lip Sync, the Tela engine or Genjutsu; Smooth FPS
  with SwarmUI's Frame Interpolation or with Continue From Last Video Frames. Audio Only skips the group.

Finding a good take (seed hunt): leave the Director passes off and set **Images** to 4 or more. SwarmUI gives image 1 the
Seed, image 2 Seed+1, and so on (with Variation Seed Strength above 0 the Variation Seed counts up instead), and the same
seed and settings always give the same first-stage video. Set Seed to the take you like, Images to 1, and turn Upscale or
Fast Motion Fix on: only the extra pass is new. The Director presets do this for you: "MiniMax H3 Director - Seed Hunt 3
Takes", then "MiniMax H3 Director - Final 2K" (Upscale 1920, compare video and first/last frames; Fast Motion Fix off).

Dialogue / voice lab: write the lines with the **💬 Dialogue** button (1.28.0, above), try voices cheaply with Audio Only
and Images 3, then give the chosen take to Init Audio so the video is lip-synced to it exactly.

## Text encoders in text_encoders and clip (1.26.4)

SwarmUI reads text encoders only from the folders of its `SDClipFolder` setting (Server Configuration, Paths). Installs
made before late November 2025 keep `clip` there, because SwarmUI never changes a saved setting, so a text encoder in
`Models/text_encoders` (where the model downloader put them before v182) was invisible to SwarmUI and to its ComfyUI
backend: the Tela engine reported `qwen3vl_32b_minimax_h3_int8_convrot.safetensors` as missing although it was
downloaded. At startup the extension now adds the missing one of `text_encoders` and `clip` after your own folders (SwarmUI
still saves its downloads in your first folder) and saves the setting, the same two folders the SECourses ComfyUI
`extra_model_paths.yaml` maps.

## Tela 0.4.7 (1.26.3)

The Tela engine is now 0.4.7 (updated SECoursesAudioTools nodes): no visible tile seams in the decoded video, Windows
host-memory fixes and faster loading on Linux. The 5.2 GB `minimax_h3_video_vae_fp16` file is no longer needed: Tela
encodes with the `minimax_h3_video_vae_int8_convrot` file the ComfyUI path already uses (the FP16 file is still used when
it is there).

## MiniMax H3 on the Tela engine (1.26.2)

**MiniMax H3 Use Tela Engine** (bottom of Core Parameters, off by default) renders the generation on
[Tela](https://github.com/sfumato-ai/tela), a C++/CUDA engine for MiniMax H3, instead of ComfyUI's PyTorch path. Your
prompt, references, init image, init audio, seed, size, length, steps, scheduler, shifts, CFG and LoRAs are taken from
the generation exactly as SwarmUI built it; only the rendering moves. ComfyUI then loads none of its MiniMax H3 models:
Tela keeps one warm server on the GPU, so the next generation with the same model, LoRAs and schedule starts at once.

- **MiniMax H3 Tela Spark** (on by default): Tela's sparse attention. In our tests on an RTX A6000 at 832 x 1248 and 4
  steps it rendered 20 s per second of video against 32 s dense and 44 s on the ComfyUI path, with the same identity and
  lip sync. Off renders every attention block (dense).
- **MiniMax H3 Tela After Render** (advanced): keep warm (default; the server keeps about 21 GB of VRAM until ComfyUI's
  models are unloaded), free VRAM (reloads in under a second) or stop server.

Works with text to video, Image To Video (Init Image as the first frame, Video End Image as the last), MiniMax H3
References (up to nine images at the same reference sizes as the ComfyUI path and audio files, in the same `<Picture N>` /
`<Audio N>` order; reference videos run on ComfyUI since 1.29.1), Init Audio lip sync (Match Duration on or off) and
the core's Video Audio Input, Audio Only (the audio is taken from Tela's video file), and MiniMax H3 Image models (one
still, with the MiniMax H3 Image enhancer, Auto size and prompt images). The mouth pass, frame interpolation and saving
run on Tela's frames as usual.

The schedule follows your Steps and Scheduler: simple, normal, sgm_uniform, beta and pika_h3_flex give Tela exactly the
sigmas ComfyUI would use (checked against ComfyUI's own numbers). Euler, LCM and (since 1.29.0) res_multistep, res_2s,
euler_ancestral, er_sde and the dpmpp_2m / 2m_sde / 3m_sde samplers run as themselves; other samplers run as Euler. Another scheduler, and MiniMax H3 Image's distilled schedule, use Tela's own
schedule. MiniMax H3 Optimizations, Low VRAM and the Video Decoder choice do not apply: Tela has its own attention, VRAM
budget and decoder.

Not available on Tela, with a message asking to turn one of them off: Genjutsu, RefMods and the RefMod Builder, Long Lip
Sync (with Init Audio Match Duration Tela renders the whole audio in one generation and windows it by itself when the GPU
needs it), Video Face Inpainting, Init Audio together with `@audio` references, GGUF models. When a generation contains anything else Tela cannot reproduce (Init Image Creativity above 0, a
refiner, Extend Video, Video Context Length, prompt regions, a variation seed, the KJNodes empty image, a FastH3 Omni checkpoint, a reference video), it runs on
ComfyUI as if the switch were off, and the reason is written to the log and to the image metadata
(`minimax_h3_engine`). After a Tela render the same key lists the engine, model, schedule and LoRAs used.

Needs the updated SECoursesAudioTools nodes on the ComfyUI backend (`SECoursesTelaH3`; run
`Windows_Install_or_Update_SwarmUI.bat`), an NVIDIA RTX 30, 40 or 50 series or RTX A / PRO GPU, and one file of the
MiniMax H3 bundle of the model downloader that the ComfyUI path does not use:
`text_encoders/qwen3vl_32b_minimax_h3_int8_convrot.safetensors` (since 1.26.3 the video VAE is the
`VAE/MiniMaxH3/minimax_h3_video_vae_int8_convrot.safetensors` the ComfyUI path uses).
Tela installs itself on first use (about 500 to 630 MB, once) into ComfyUI's `models/tela` folder.

## MiniMax H3 Image left to its own extension (1.25.1)

The token meter and the H3-only controls now follow the MiniMax H3 video model class (`minimax-h3`) exactly. SwarmUI's
MiniMax H3 Image models (`minimax-h3-image`) start with the same letters and showed the video token meter and controls;
they use the MiniMaxH3Image extension instead.

## Videos decoded at the output size (1.25.0)

**MiniMax H3 Downscale Videos To Output** (on by default, beside Reference
Image Size) decodes every reference video, including the Genjutsu and
Background Replace clip, straight to the output's pixel area: the aspect ratio
is kept and a smaller clip is never enlarged. Trim window, frame selection,
the 24 FPS frame blending and the soundtrack are the same as before; only the
size the frames are held at changes. Before, each video was first decoded at
its full size and frame rate in 32-bit float, so a 10.8 s 4K 60 FPS clip took
about 64 GB of RAM (about 129 GB at the peak); now it takes about 6 GB. Turn it
off to get the previous full-size decoding. Needs the FoleyExtension node
`SECoursesLoadVideoB64AtSize`; with an older backend the extension logs a
warning and decodes at full size. Images keep their own Reference Image Size.

In Genjutsu masked edit and Background Replace, a clip whose aspect ratio
differs from the output by more than 2 % (Match Clip Aspect off) is now
centre-cropped to the output's shape instead of stretched.

## Optional LightVAE video decoder (1.24.1)

**MiniMax H3 Video Decoder** selects None (original), INT8 ConvRot LightVAE or
the original-precision FP32 Comfy LightVAE decoder. It changes final H3 video
decoding only; references still use the original video encoder and audio keeps
its own VAE. Long Lip Sync accepts this option through `decode_vae`. Image
refiner decoders are excluded. The final graph traces VAE optimization wrappers
to the H3 loader before replacing decoding. Applying existing presets resets this option to
None; the new FastH3 Omni LightVAE preset selects INT8 and exact Low VRAM mode.

Download the MiniMax-H3 or FastH3 Omni Core Bundle for the INT8 decoder. FP32
decoder/encoder alternatives are individual catalog choices, saved under the
same shared `VAE/LightVAE` folder. The native Comfy checkpoints were verified
as F32 storage. No duplicate original H3 VAE or text encoder is required.

LightVAE is block-pruned and changes reconstruction. Compare detail with None
for each project; this preset makes no universal speed or quality claim. All
gallery references, prompt batches, seed/resolution controls and optional user
LoRAs stay available. Requires current native LightVAE support in ComfyUI
(validated with v0.43.0).

## Genjutsu task adapters and mono audio (1.23.0)

Genjutsu Method now offers the original inverted-reference path, the same path with a task
LoRA, and an aligned original-frame guide with a task LoRA. Character Swap v1.1 is selected
for a video background; an image background loads training adapter V2 then Motion Transfer
v1.0, all at strength 1. The recipes follow [Henge](https://github.com/alisson-anjos/Henge).
Aligned mode excludes the guide from native video references, uses native Add Guide and
dense INT8 attention, and automatically skips the sparse/cache optimizer. It costs more
tokens; it does not guarantee better timing or identity on every clip. FastH3 stays at
eight steps without a turbo LoRA; the quality preset stays at twenty steps.

FoleyExtension now normalizes mono/surround reference audio to H3's stereo layout, including
RefMods. This prevents the reproducible one-channel `[356, 32]` / `[712, 32]` row-packing
failure. Stereo input is unchanged. Update both this extension and FoleyExtension, then
download the current MiniMax-H3 or FastH3 Omni Core Bundle (the three task adapters are
included).

## Dragging from History (fixed in 1.22.4)

A video or image dragged from SwarmUI's History onto the prompt is attached as itself again: a video becomes
`@video1` with its motion and soundtrack, an image keeps its full size. Before 1.22.4 the uploader took the small
preview picture Chrome attaches to the drag, so a History video arrived as a still `@image1` and an image as its
thumbnail. Files dropped from Explorer are handled as before.

## Video trim (fixed in 1.22.2 and 1.22.3)

1.22.2: Add With Trim and the scissors on an attached video card trim the video on the server again. SwarmUI
renamed its video editor API from EditVideo to EditMedia on September 16, 2026, so on current SwarmUI both
stopped with "Failed: Unknown API route". The uploader now calls EditMedia and falls back to EditVideo on older
SwarmUI builds. Audio trimming, which runs in the browser, was not affected.

1.22.3: a trimmed video keeps its source file's name: cold_open.mp4 becomes cold_open-edited-1.mp4 instead of
cold_openmp4-edited-1.mp4, and trimming that card again gives cold_open-edited-2.mp4.

## MiniMax H3 Genjutsu (1.22.0, fixed in 1.22.1)

1.22.1: the base sampler's audio/video latent now takes the clip's length and the guide's size. In 1.22.0 it kept
Text2Video Frames (124) and the base Width x Height, so a trimmed 4.5 s clip gave a 5.2 s video and a portrait clip
came out landscape. The token meter beside the prompt also follows Genjutsu now (the clip's length and aspect, the
motion guide as @video1, the Genjutsu template's text) instead of showing 124 frames at Width x Height.

The new **MiniMax H3 Genjutsu** group replaces the person in a video with your character. Turn on MiniMax H3
References, attach the clip beside the prompt as `@video1` (Add With Trim picks the part to use) and one image of
the new character as `@image1`, leave the prompt empty and Generate. The result keeps the clip's motion, timing,
camera, lip movements, length, aspect ratio and original soundtrack. The SECourses presets **MiniMax H3 Genjutsu -
FastH3 Omni 8 Steps** and **MiniMax H3 Genjutsu - Ref2VA 20 Steps** set everything up.

- SAM 3.1 (`sam3.1_multiplex_fp16.safetensors` in Models/Stable-Diffusion, MiniMax-H3 and FastH3 Omni Core
  Bundles) finds **Genjutsu Target** (`person`, or eg `man in red:1`) in every frame and inverts only the
  performer, so H3 copies the motion but not the identity or costume. **Genjutsu Motion Guide Megapixels** (0.15)
  sets the guide's size; **Detection Threshold** and **Mask Grow** are advanced options.
- **Genjutsu Auto Describe** (on): a local Qwen3-VL 8B (`qwen3vl_8b_int8_convrot.safetensors`, also Qwen Image
  2.1's encoder) describes the character image and the clip, and the Genjutsu prompt names the new outfit, the
  action, the setting, the lighting and the framing. Short notes typed in the prompt are added to the shot; a
  complete MiniMax H3 prompt (with `subject_definitions:`) is used as written. **Genjutsu Spoken Words** gives
  word-by-word lip sync. Without a description the performer's costume can carry over.
- **Genjutsu Background**: `video (character replacement)` keeps the clip's location, lighting and framing;
  `image (motion transfer)` keeps the character image's background and takes only the motion.
- **Genjutsu Lock Clip Audio** (on) locks the clip's soundtrack into the H3 audio stream like Init Audio (closer
  lip sync in our tests); the saved video carries the clip's own audio either way. A silent clip gets
  generated ambience. **Genjutsu Match Clip Aspect** (on) keeps your Width x Height area with the clip's aspect.
- The output length is the clip's (24 FPS, 17k+5 frames); Text2Video Frames, Init Image and Init Audio are not
  used. Video Face Inpainting and the Mouth Pass follow the Genjutsu length and prompt.
- The backend nodes are `SECoursesH3GenjutsuMotionGuide` and `SECoursesH3GenjutsuPrompt` from
  [FurkanGozukara/FoleyExtension](https://github.com/FurkanGozukara/FoleyExtension); the group appears only when
  the backend has them and a MiniMax H3 model is selected.

## FastH3 Omni and VSA (1.21.0)

FastH3 Omni (FastVideo and Nuva Lab) is MiniMax H3 Ref2VA distilled to 8 steps; SwarmUI detects it as a
MiniMax H3 model, so every feature here works with it: references, Init Audio and Long Lip Sync, Audio
Only, Video Face Inpainting and the Mouth Pass. Use 8 steps, CFG 1, Euler / simple and no turbo LoRA; the
SECourses FastH3 Omni presets set this up.

- **MiniMax H3 Speed Sparse Attention** has a new `vsa` choice: the Video Sparse Attention FastH3 models
  were trained with, on every step and block, without the speed benchmark. Turn **MiniMax H3 Optimizations**
  on, **First Block Cache** off and choose `vsa`. FastH3 Omni INT8 at 1344x768 on an RTX 5090: sampling about
  1.4x faster for 5 s and 1.9x for 10 s, same quality in our tests. Models without the learned VSA branch
  (plain MiniMax H3) stay dense. Needs ComfyUI-TeaCache `eb845c5` or newer.
- SwarmUI loads and downloads its NVFP4 Qwen3-VL 32B for every MiniMax H3 model. When that file is missing
  and `qwen3vl_32b_minimax_h3_int8_convrot.safetensors` (FastH3 Omni Core Bundle) is installed, the extension
  uses the INT8 ConvRot encoder instead of downloading another 15.7 GB file. A chosen Qwen Model always wins.
- Audio Only keeps FastH3 Omni for text-only and reference prompts (no FL2VA routing, no warning).

## MiniMax H3 Mouth Pass (1.20.0)

The new **MiniMax H3 Mouth Pass** group (closed by default, directly after Video Face Inpainting) restores
only the mouth of every final frame with aligned CodeFormer and blends it back through a feathered mouth
mask: the recipe of AvatarForever's Mouth Enhancement and of the ComfyUI MiniMax H3 Lip Synch preset
(fidelity **0.9**, blend **0.7**). Frame count, timing, audio and every pixel outside the mouth stay the same.

- It runs on the final frames of any MiniMax H3 video: text, references, Image To Video and Init Audio
  generations, after Image To Video and Extend Video and before frame interpolation and the save
  (`SECodeFormerMouthImages`, workflow step 13).
- With **MiniMax H3 Long Lip Sync** the long node restores each decoded chunk itself before encoding
  (`SEH3LongLipSync` mouth inputs), because it writes its own MP4.
- It follows the MiniMax H3 model gating of Long Lip Sync, and the server ignores a leftover value when no
  MiniMax H3 model is selected.
- Needs SECoursesAudioTools with `SECodeFormerMouthImages`, `codeformer.pth` in Models/facerestore_models and
  `models/buffalo_l/det_10g.onnx` under Models/insightface (both in the MiniMax-H3 Core Bundle). Model and
  detector names are advanced options; nothing is downloaded automatically.

Init Audio outputs carry the original soundtrack again. SwarmUI's final save rebuilds the output save node
from the current media, which replaced the swap to the user's own audio with the VAE-decoded audio stream;
the swap now also runs after that final save.

## Long Lip Sync with other models and its token estimate (1.19.1)

**MiniMax H3 Long Lip Sync** and its window and overlap controls now follow the same model gating as
Init Audio: they are shown and sent only while a MiniMax H3 base model, or a MiniMax H3 Video Model in
Image To Video, is selected. Before, the checkbox stayed on after a Long Lip Sync preset, and every later
generation with another model (for example a FLUX preset) failed with "H3 Long Lip Sync requires Init
Audio and a MiniMax H3 model or Video Model". The server also ignores a leftover Long Lip Sync value when
no MiniMax H3 model is selected, so API clients and old presets are covered too.

The prompt token meter now estimates one Long Lip Sync window (at most **H3 Long Window Frames**) instead
of the whole Init Audio, which turned the meter red for any soundtrack longer than a few seconds although
each window is sampled separately.

## Saved RefMods and builder (1.19.0)

Enable **MiniMax H3 RefMods** and use **Add RefMod** or **Import files**. Every row
is optional, with its own enable checkbox, detail-retention strength and
`all` / `visual` / `audio` component filter. Cite `@refmod1`, `@refmod2`, etc. in
the prompt. A bundle may represent several numbered pictures, videos or audio
references. Normal prompt attachments can be used alongside saved files.

Files are stored on the **ComfyUI backend** in `models/refmods` (SwarmUI's sibling
`Models/refmods` is also discovered). Refresh after copying or building a file.
There is no fixed number of file slots; context size and VRAM limit practical
use. The picker shows their additional reference-token cost. Empty, disabled and
zero-strength rows preserve ordinary generation. Active files automatically select
the matching Ref2VA checkpoint and the supplied 4/8-step Ref2V turbo LoRA.

Apply **MiniMax H3 RefMod Builder - Images Video Audio - 261009**, attach media
above the prompt, set **RefMod Name**, and Generate. Only the backend video/audio
VAEs execute; a source preview returns to SwarmUI. **One character** groups photos
as one visual reference; **Separate references** keeps independent pictures.
Resolution 512 and compression **none** are the starting defaults. Compression
uses spatial pooling, not gradient training. Videos include their soundtracks.
Existing files receive numbered names. A portable bundle supports 256 members.

The updated FoleyExtension backend reads MiniMaxH3Mod v4/legacy standalone files,
v5 bundles and Fantastic files with embedded encoder frames. New bundles work in
both projects. Audio-only use should select the **audio** component of mixed
bundles. Both native long lip-sync presets support RefMods. This feature adds
reference conditioning, not a guarantee of exact identity or voice cloning.

The builder is included in `presets/H3_RefMods.json` and in the installer preset
pack. Use the current installer/update scripts to obtain both this extension and
the matching FoleyExtension nodes; no third-party RefMod pack is required.

## Prompt media uploader for every model (since 1.15.0)

The prompt attachment area is upgraded for every model, not only MiniMax H3. SwarmUI's own prompt media
(`promptimages` / `promptvideos` / `promptaudios`: the attachments used by LTX 2.5 Audio To Video, the LTX-2
voice reference, Kontext / IP-Adapter images and so on) stays exactly what the core sends; the extension adds
the missing interface around it (`Assets/secourses_prompt_media.js` and `.css`, loaded before the MiniMax H3
script):

- A toolbar above the prompt: **Add Image / Video / Audio** (several files at once, type detected from the
  MIME type or the extension), **Select From Inputs** (SwarmUI's inputs browser, persistent files), **Add With
  Trim** (one video or audio with an exact start/end window: audio is cut sample-accurately in the browser to a
  WAV, video is trimmed on the server through SwarmUI's video editor API and the saved `inputs/edited_video`
  file is attached), **Clear**, an attachment count and a context hint.
- Real cards instead of the native 128 px thumbnails: audio gets a waveform player (play/pause, click to seek,
  elapsed / total time), video a preview with hover controls and a mute toggle, images a fixed frame; every card
  shows its type and number (`Audio 1`), duration / resolution and filename, with the core's ☰ menu (Split
  Audio, Advanced Video Editor, Remove) and × on hover.
- ✂ on an attached video or audio card (since 1.16.0) trims that card in place: the same popup opens on the
  attached media, audio is re-sliced in the browser, video is re-trimmed on the server, and the card keeps its
  position with a `✂ start – end` note.
- Drag cards left/right to reorder attachments of the same type; the card order is the order SwarmUI sends.
- Paste video and audio files into the prompt box (the core only pasted images); drag and drop keeps working,
  with a clearer drop highlight.
- LTX 2.5 Audio To Video: while that parameter is on, the first audio card is marked **source audio** and the
  toolbar says which attachment the video follows, or warns when no audio is attached yet.

The MiniMax H3 reference uploader described below takes over while a MiniMax H3 model is selected; both
uploaders share the trim popup (`SECoursesTrimPopup`), and since 1.16.0 every MiniMax H3 video or audio
reference card has its own **✂ Trim** button: a video keeps its full data and only the backend trim window
changes (the popup preselects the current window; select the full range to clear it), an audio reference is
sliced again in the browser.

## Options under enable checkboxes are sent only while enabled (since 1.17.0)

SwarmUI's `DependNonDefault` rule should hide an option, and leave it out of the generation request, while the
checkbox it depends on is off. The core compares the checkbox value `false` with the default `"false"` using `==`,
which never matches, so every SECourses option group (AvatarForever, Qwen Unified, SVI Pro, LTX 2.3 Foley, LTX 2.5
Audio To Video, Licon MSR, MiniMax H3 References, Video Face Inpainting) was shown and sent with every generation.
SwarmUI then wrote about 85 of these options into every image as `unused_parameters`, and listed and SHA-256 hashed
the model files they name under `sui_models` (Gemma 3 12B, Qwen3-VL 8B, Wan 2.2 14B, ... in a Z-Image picture).

`Assets/secourses_param_dependencies.js` (loaded first; it serves every SECourses extension) applies the rule with
a text comparison for checkbox masters: those options stay hidden while their checkbox is off, and `getGenInput`
drops them, so Generate, grids, batch tools and the Comfy workflow import send only what the workflow uses. Turning a
feature on sends its options exactly as before. Other masters are compared exactly as the core does, so once the core
compares checkboxes correctly the script removes nothing more. API clients still send whatever they send.

## Video and Audio Shift (Advanced Sampling)

Since v1.14.0, **MiniMax H3 Video Shift** and **MiniMax H3 Audio Shift** are
available in SwarmUI's **Advanced Sampling** panel whenever a MiniMax H3 base
model or Image To Video model is active. Both controls are optional: with their
toggles off, SwarmUI keeps choosing the model defaults automatically (normally
video `12` and audio `3`).

Turn on either control to override only that stream. The explicit Video Shift
takes precedence over SwarmUI's generic Sigma Shift for MiniMax H3. The values
are applied to text-to-video, image-to-video, reference-to-video, Audio Only,
and any additional MiniMax H3 model load in the same workflow.

## Live token meter (beside the prompt)

Since v1.13.0 the reference toolbar shows the estimated packed-sequence length of the generation
you have configured, eg `Tokens ≈37.7k / 109k (35%) · 1344×768 · 124f · 5.2s · text to video`.
MiniMax H3 runs full attention over one packed sequence, `[text | references | audio | video]`, so
this number is what drives VRAM and speed. It updates live as you type, change the resolution,
frames / duration, Text2Video Frames or Video Frames, add or remove references (their real size,
duration and trim window are read in the browser), pick an Init Audio (its length becomes the
video length by default) or an Init Image / Video End Image with a MiniMax H3 Video Model, switch
Reference Image Size or Reference Max Seconds, or toggle Audio Only. Hover the meter for the
breakdown.

- The math reproduces ComfyUI's own `PackedLayout` (`comfy/ldm/minimax/model.py`) and the
  `MiniMaxH3ReferenceToVideo` reference sizing in `Assets/minimax_h3_tokens.js`, the same file
  the FoleyExtension gallery node uses inside ComfyUI, where it is verified against ComfyUI. Only
  the prompt's Qwen token count is a heuristic (within a few percent).
- MiniMax documents no hard token limit; the budget (109,062) is the packed length of the model's
  documented maximum output, 15 s at the 768×1344 canvas cap, the envelope the released checkpoints
  were tested for. Above it generation still runs, but slower, with more VRAM and outside the
  quality-tested range (the bar turns red); above 299,593 the SageAttention kernels overflow int32.
- The meter is model-agnostic: estimators register per model compat class
  (`PromptTokenEstimators` in `Assets/minimax_h3_prompt_references.js`), so a future model that
  supports references or has a token budget only needs its own entry. It also follows the Image To
  Video group, so an image model + MiniMax H3 Video Model shows the video stage's tokens.

## Init Audio (parameter group, above Init Image)

Since v1.12.0 an **Init Audio** group sits directly above **Init Image**. Upload or select one
soundtrack there and MiniMax H3 keeps that audio **exactly** as the video's audio track while it
generates the picture to match it: lipsync, action timing, ambience. It is the same idea as an
optional init image and it is *not* an audio reference: nothing has to be mentioned in the prompt,
just describe who speaks and how (eg *the woman speaks the words we hear, natural lip movements*);
the words themselves come from the audio.

- Works with a text-only prompt (FL2VA), with **MiniMax H3 References** (Ref2VA), and with the
  **Init Image + Image To Video** flow when the Video Model is a MiniMax H3 model (set Init Image
  Creativity to 0 as usual). It also stacks with H3 Optimizations, Low VRAM, and Video Face Inpainting (the
  face pass keeps the same locked audio).
- **Init Audio Match Duration** (default on) makes the video as long as the audio, rounded up to the
  model's 17k+5 frame grid at 24 FPS, ignoring Text2Video Frames / Video Frames. Turn it off to keep
  your own frame count: longer audio is cut, shorter audio is padded with silence.
  Since 1.18.1 this also resizes SwarmUI's own text-to-video, image-to-video and reference
  latents (`SwarmEmptyMiniMaxH3LatentAV`, `SwarmMiniMaxH3CollectReferences`); 1.18.0 left those
  at the frame count from the parameters.
- Behind the scenes the extension uses the `SECoursesMiniMaxH3InitAudio` node from
  [FurkanGozukara/FoleyExtension](https://github.com/FurkanGozukara/FoleyExtension): the soundtrack
  is encoded once with the audio VAE, locked into the joint audio/video latent with a nested noise
  mask (video is denoised, audio is kept exact at every step) and given to the model as a clean t=1.0
  audio guide through ComfyUI's native MiniMax H3 guide mechanism, mirroring the
  `multimodalart/minimax-h3-audio-to-video` Space. The saved MP4 carries your original audio
  (normalized to 32 kHz stereo) rather than a VAE round trip. The group is designed to host other
  audio-video architectures later; with a non-H3 model it errors clearly.

## Native SOL and long lip sync (1.18.0)

**MiniMax H3 Optimizations** replaces the historical 4x label while retaining the saved
`minimaxhxspeed` parameter ID. It wraps the shared backend's native ComfyUI SOL adapter,
optional FirstBlockCache and batched VAE decoding. SOL and caching have separate switches.
SOL `auto` benchmarks complete projected attention, checks finite output and requires a 5%
win; `enabled` skips that benchmark and `disabled` retains the incoming attention path.
Both SOL and cache reuse are approximate. There is no universal 4x speed claim.

**MiniMax H3 Long Lip Sync** under Init Audio generates the complete soundtrack automatically
with held latent overlap, native denoise masks and incremental video decoding. Its window and
overlap controls apply to both the reference and Image To Video paths. It reduces drift from
pixel re-encoding but does not guarantee indefinite identity or invisible joins.

See the [usage, presets and measured limits](LONG_LIP_SYNC.md). The long-mode presets default
SOL/cache off, select the matching Turbo 4 LoRA and use 832x1248 at 24 fps. Import them from
[presets/H3_Long_Lip_Sync.json](presets/H3_Long_Lip_Sync.json). The ordinary short Init Audio
path and its optional face pass remain available when Long Lip Sync is disabled.

## MiniMax H3 Low VRAM (Core Parameters checkbox)

Since v1.9.0 a **MiniMax H3 Low VRAM** checkbox sits at the bottom of Core Parameters, on the
same visibility rule: a MiniMax H3 model selected *and* the `MiniMaxH3LowVRAM` node present on
the backend. It is off by default; switch it on when a resolution or duration otherwise runs
out of memory.

It releases the fused qkv buffer and the normed block input at their last use and runs the
feedforward in token chunks. Unlike the speed parameter this changes nothing about the
result: feedforward rows are independent and the INT8 activation quantizer works per row, so
the output is bit-for-bit identical — verified end-to-end, where a full generation with it on
decoded to pixel-identical and audio-identical output. It is not slower either, since the
smaller working set keeps more of each matmul in cache. It stacks with **MiniMax H3 Optimizations**.

Measured on one real-geometry H3 block at 38k packed tokens on an RTX 5090: 3.84 GB peak
unpatched, 3.30 GB with this on.

**MiniMax H3 Low VRAM Max Saving**, which appears in Core Parameters directly beneath the Low
VRAM checkbox once that is ticked, additionally splits attention into head groups, taking the
same measurement down to 2.25 GB — roughly 40% instead of 15%.
That part is not output-preserving: heads are mathematically independent, but an attention
kernel picks its tiling and quantization scales from the tensor it is handed, so a head group
can round about one bf16 ulp differently than those heads do inside the whole tensor, and a
diffusion sampler amplifies that into a different — not worse — video. Whether it happens
depends on the backend *and* the sequence length (SageAttention measured exact up to 8k
tokens and not at 16k; xformers was the reverse), which is why it is an explicit choice
rather than something the extension guesses at.

## Video Face Inpainting (parameter group)

Since v1.10.0 (faces selection since v1.11.0) a **Video Face Inpainting** group appears between Core Parameters and Text To
Video whenever a MiniMax H3 model is selected and the backend has the MiniMax H3 face nodes
(`MiniMaxH3FaceStitch` and friends from FurkanGozukara/ComfyUI-TeaCache). It is off by default
and costs nothing while off.

Turn on **Video Face Inpainting** and the extension appends the same second pass the SECourses
ComfyUI presets ship: a YOLO face model (`Face Inpaint Detector`, default
`yolov9e-face-lindevs.pt` from `Models/yolov8`) tracks the subject's face in every decoded
frame, the crops are regenerated on a 384-768 px canvas with the same H3 model as img2img
(**Face Inpaint Denoise**, default `0.55`; the main pass's audio latent is copied and frozen so
speech and lipsync are untouched), and the result is stitched back with feathered,
colour-matched blending. The main prompt is reused with an identity-preserving detail clause,
and when MiniMax H3 References are attached the face pass is conditioned on the same references.

- **Face Inpaint Faces** (default `1`): which faces to refine. Faces are ranked by size - `1` = the biggest face
  in the clip (average detected face height over the whole clip; ties go to the face on screen longer), `2` = the
  second biggest, ... `1` behaves exactly like before, `2` refines only the second biggest, `1,3` faces 1 and 3, `all`
  every detected face. Spaces, `;` and case do not matter; missing ranks are skipped. Each selected face is refined in
  its own pass (time scales with the count), and a hallucination guard keeps neighbours' faces and any face H3 invents at
  their original pixels (frames where H3 rewrote the head are not pasted).
- **Face Inpaint Geometry Lock** (default on): re-aligns each regenerated crop onto the source
  face with dense optical flow before pasting, which removes the slight per-frame shaking /
  tilting the face pass otherwise introduces while keeping the regenerated detail.
- **Face Inpaint Size Aware Stitch** (default on): full refinement for faces up to 60 px,
  fade to the source between 60-180 px, original pixels at 180 px and above.
- **Face Inpaint Size Scaled Denoise** (default off) with editable start/end multipliers.
- Steps, sampler, scheduler, detection confidence, crop factor, canvas mode and identity
  tracking match the preset defaults (`20`, `res_multistep`, `simple`, `0.35`, `2.2`,
  `auto_capped_768`, on).
- **Face Inpaint Detector** (since v1.13.1) never blocks a generation: the dropdown always lists
  the tested default (marked "not downloaded yet" until `yolov9e-face-lindevs.pt` is in
  `Models/yolov8`), the value is not validated against SwarmUI's YOLO list (the UI sends it even
  while Video Face Inpainting is off), and when the pass actually runs a missing / stale name
  falls back to another available face model (logged) or is handed to the ComfyUI node, which
  reports clearly where to place the model. This fixes the "Invalid value for param Face Inpaint
  Detector - '' - must be one of: ``" error users without any YOLO model hit on every generation.

The group is designed to host other video architectures later; today it errors clearly when
enabled with a non-H3 model.

## Audio-only quality mode

**MiniMax H3 Audio Only** uses the model's minimum 32x32 disposable video canvas,
decodes only the sampled audio latent, and returns lossless FLAC without decoding or
saving generated video. The quality-first preset uses 50 `res_multistep` / `beta`
steps at 24 FPS and leaves the speed optimizer off by default.

The extension selects FL2VA automatically for text-only prompts and Ref2VA when any
attachment is present. In audio-only mode, a reference video is decoded directly as
soundtrack audio; its frames are not decoded or passed to conditioning, and `@video1`
maps to `<Audio 1>`. **Reference Max Seconds** defaults to 15 per attachment, but this
is not a hard cap. Longer references and output above the quality-tested 4-15 second
range are allowed up to the native MiniMax H3 node limit and remain experimental.

## Reference uploader

It exposes the model's complete dynamic reference limits in SwarmUI:

- One prompt-adjacent uploader for images, videos, and audio
- Native SwarmUI prompt video/audio attachments are recognized by the same cards, token autocomplete, and Ref2VA workflow
- Strict MiniMax H3 architecture scoping, leaving every other model's native prompt-image uploader unchanged
- Drag-and-drop and clipboard media support directly on the main prompt
- Up to 9 images through Prompt Images
- Up to 3 videos, resampled to 24 FPS in video mode and bounded by the user-selected Reference Max Seconds
- Up to 3 standalone audio references
- Automatic soundtrack pairing for every reference video
- Colored `@image1`, `@video1`, and `@audio1` reference tokens with prompt-bar pills
- Clear toolbar guidance that `<Audio 1>` addresses `@video1`'s soundtrack while
  `@audio1` remains the first standalone audio file
- `@` autocomplete in the prompt with reference thumbnails
- Click any attachment card to insert its token at the cursor
- Drag attachment cards left/right to reorder them; tokens renumber by position
- Removing or reordering attachments never edits the prompt text
- Mixed or single-modality reference generation
- Current-ComfyUI first/last-frame batching compatibility

## Add A Reference With Trim

The green **Add A Reference With Trim** button next to **Add References** adds one
video or audio reference through a trim popup: pick the file, preview it, and drag
the start/end handles (or type exact seconds) to select the window to use. The
timeline supports click-to-seek, set-start/set-end at the playhead, and a
window-only preview. Leaving the full range selected adds the file untrimmed.

- Audio is cut sample-accurately in the browser and attached as a WAV of just the
  selected window.
- Video keeps its full quality: the untouched file is uploaded and the selected
  window is applied on the backend by the exact ComfyUI `Video Slice` node (also
  honored for the soundtrack in Audio Only mode), so nothing is re-encoded in the
  browser. The card shows a `✂ start – end` badge, and windows follow their card
  when attachments are reordered.

## Referencing attachments in the prompt

Use any MiniMax H3 checkpoint and add references with the **Add References**
button, drag-and-drop, or paste. Every attachment card shows its own colored
token, eg `@image1`. Mention attachments in the prompt in any of these ways:

- Type `@` in the prompt box and pick from the autocomplete list
- Click an attachment card to insert its token at the cursor
- Type the token by hand: `@image1`, `@video2`, `@audio1` (case is ignored;
  aliases and harmless spacing such as `@IMG # 1`, `@ picture 1`, `@vid2`,
  and `@sound1` also work)

Tokens render as colored pills in the prompt bar, matching their attachment
card's color. Attachment numbering follows card position: drag cards
left/right to reorder them and the tokens renumber accordingly. Your prompt
text is never modified when attachments are removed or reordered — a token
pointing at a missing attachment shows in red and is simply omitted at
generation time, so it never causes an error.

At generation time the tokens are translated to the `<Picture i>`, `<Video i>`,
and `<Audio i>` labels the MiniMax H3 model expects (audio labels are offset
past video soundtracks automatically). With `@video1` and standalone `@audio1`
attached, use `<Audio 1>` for `@video1`'s soundtrack; `@audio1` remains the
standalone file and is translated to `<Audio 2>`. In audio-only mode, video
tokens become audio tokens because only their soundtracks are used. Typing
Typing those native labels directly also works, and they get the same colored pills.
Case, spacing, optional `#`, and the same aliases are normalized before the
prompt reaches MiniMax, so `<picture1>`, `<PICTURE 1>`, and `< image #01 >`
all become the exact model label `<Picture 1>`.
