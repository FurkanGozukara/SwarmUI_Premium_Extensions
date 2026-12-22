# SenseNova Realita

Turn one photo into a talking video with sound, of any length. The extension
runs SenseNova Realita V1 (built on MiniMax H3) through the SECoursesAudioTools
Realita nodes: 24 FPS, written in chunks of 17 frames with 4 steps each, so the
length is not limited by VRAM. The MP4 lands in SwarmUI's History.

## Three ways to use it

| You give | Audio Use | Result |
|---|---|---|
| photo + words in the prompt | `Realita speaks the script`, or leave the default and attach no audio | Realita speaks the words in a voice of its own; **Voice** describes it |
| photo + words + a short voice clip | `speak in the voice of the audio` | the words are spoken in that voice |
| photo + a complete recording | `lip-sync to the audio` (default) | the person performs the recording, which stays the soundtrack |

## How to use it

1. Select the **SenseNova_Realita_V1_INT8_ConvRot** main model (the SenseNova
   Realita V1 Core Bundle of the model downloader).
2. Switch **SenseNova Realita Enabled** on.
3. Set an **Init Image**: the person, the clothes and the place.
4. Write the words in the prompt, or add the audio in **SenseNova Realita
   Audio** (audio attached to the prompt works too) and choose **Audio Use**.
5. Set the size. **Video Shape** `follow the photo` (the preset's choice) keeps
   the number of pixels of Width x Height in the shape of your photo; `exact`
   uses **Width** and **Height** themselves: 1344x768 for a wide video, 768x1344
   for a vertical one. Sizes are rounded to multiples of 32.
6. Generate. Live previews show the newest frames while the video is made.

## The prompt

- **Spoken words:** write what the person says. `[raises his right hand]` before
  a sentence sets the gesture of that sentence.
- **Lip-sync:** the prompt is optional and gives directions for the performance.
  A line such as `0:12 raises his hand` gives a direction at that time.
- A finished Realita JSON script (`global_text` and `segments`) is used as
  written.

**Performance Direction** says how the person performs in the whole video,
**Gestures** how much they move, **Speaking Speed** how much time a sentence
gets. **Describe Photo** (on) lets Qwen3.5 9B describe your photo for the script
and **Transcribe Recording** (on, advanced) lets Whisper write the words of a
recording into it.

**Check Words** (on): Realita sometimes leaves out a word when it speaks by
itself. Whisper then listens to every finished part, and a part with missing
words is made again, up to two times. A recording never needs this.

**Seed**, **Prompt**, **Width**, **Height** and ordinary **LoRAs** from
SwarmUI's LoRA list apply. Steps, CFG Scale, Video FPS (always 24), frame counts
and SwarmUI's refiner controls do not. **Steps Per Chunk** (4) and the memory
and encoding settings are under Display Advanced Options.

The MiniMax H3 options of the MiniMaxH3References extension (Init Audio, Long
Lip Sync, Director, speed and memory switches) are hidden while a Realita model
is selected, because a Realita video does not use them.

## Models

All files come in the **SenseNova Realita V1 Core Bundle** of the SwarmUI Model
Downloader; the extension downloads nothing.

| Parameter | Default file | Folder |
|---|---|---|
| Main model | `SenseNova_Realita_V1_INT8_ConvRot.safetensors` | `diffusion_models` |
| Text Encoder | `qwen3vl_32b_minimax_h3_int8_convrot.safetensors` | `text_encoders` |
| Photo Describer | `qwen3.5_9b_int8_convrot.safetensors` | `text_encoders` |
| Video VAE | `MiniMaxH3/minimax_h3_video_vae_int8_convrot.safetensors` | `VAE` |
| Audio VAE | `MiniMaxH3/minimax_h3_audio_vae_fp32.safetensors` | `VAE` |
| Whisper Model | `LongCat_Whisper_Large_V3_fp16.safetensors` | `audio_encoders` |

The backend needs SECoursesAudioTools with the Realita nodes:
`Windows_Install_or_Update_SwarmUI.bat` installs and updates it.
