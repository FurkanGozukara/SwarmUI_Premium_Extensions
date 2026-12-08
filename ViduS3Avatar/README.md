# Vidu S3 Avatar

Turn one photo and a voice recording or a song into a lip-synced video of that
person talking or singing, as long as the audio itself. The extension runs
Vidu S3 Avatar Mini (19B) through the SECoursesAudioTools Vidu S3 nodes with the
official recipe: 0.5 second chunks that continue from each other, the 13B
refiner that doubles the size for sharp frames, and the LightVAE decoder. The
MP4 keeps your original audio and lands in SwarmUI's History.

## How to use it

1. Select the **Vidu_S3_Avatar_Mini_INT8_ConvRot** main model (the Vidu S3
   Avatar Mini Core Bundle of the model downloader).
2. Switch **Vidu S3 Avatar Enabled** on.
3. Set an **Init Image**: the person and the first frame. The video takes the
   photo's shape.
4. Attach the voice or song to the prompt (drag it into the prompt box). The
   video length follows the audio; **Duration Seconds** and **Audio Start
   Seconds** select a part of it. Choose **Performance** speech or singing.
5. The prompt is optional. With **Auto Describe** on (default), Qwen3.5 9B looks
   at your photo and writes the official per-segment prompt timeline: who it
   shows, the place, the style and the framing, so the face stays true to the
   photo. A sentence in the prompt box becomes the action of every segment. A
   full seven-section prompt or a JSON timeline
   (`[{"time_range": [0, 4.5], "prompt": "..."}, ...]`) is used as written.
6. Generate. Live previews show the newest frames while the video is made.

**Resolution** 512 is the official default; 768, 720p and 1080p make bigger,
sharper videos. Turn the **VRAM Saver** on at 768 and above and on GPUs with
24 GB or less: the same video, with the frame memory kept in system RAM.
**Refiner 2x** (on) is the official recipe; off is faster at the backbone size.
**Mouth Enhancement** runs aligned CodeFormer on the mouth only.

**Seed**, **Prompt** and ordinary **LoRAs** from SwarmUI's LoRA list (applied to
the backbone) apply. Width and Height, Steps, CFG Scale, Video FPS (always 24)
and SwarmUI's refiner controls do not.

## Models

All files come in the **Vidu S3 Avatar Mini Core Bundle** of the SwarmUI Model
Downloader; the extension downloads nothing.

| Parameter | Default file | Folder |
|---|---|---|
| Main model | `Vidu_S3_Avatar_Mini_INT8_ConvRot.safetensors` | `diffusion_models` |
| Refiner Model | `Vidu_S3_Avatar_Refiner_INT8_ConvRot.safetensors` | `diffusion_models` |
| Text Encoder | `Vidu_S3_T5Gemma_9B_Encoder_INT8_ConvRot.safetensors` | `text_encoders` |
| Prompt Writer | `qwen3.5_9b_int8_convrot.safetensors` | `text_encoders` |
| VAE | `Wan/wan2.2_vae.safetensors` | `VAE` |
| Light Decoder | `Vidu_S3_LightVAE_Decoder.safetensors` | `VAE` |
| DAC / Wav2Vec Encoder | `Vidu_S3_DAC_Audio_Encoder_FP32.safetensors`, `Vidu_S3_Wav2Vec2_Base_960h_FP32.safetensors` | `audio_encoders` |

The backend needs SECoursesAudioTools with the Vidu S3 nodes:
`Windows_Install_or_Update_SwarmUI.bat` installs and updates it.
