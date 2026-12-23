"""Joins the sound of a MiniMax H3 <extend:> part to the part before it."""
import torch


class SwarmMiniMaxH3JoinSound:
    @classmethod
    def INPUT_TYPES(cls):
        return {
            "required": {
                "audio1": ("AUDIO",),
                "audio2": ("AUDIO",),
                "crossfade_seconds": ("FLOAT", {"default": 0.05, "min": 0.0, "max": 5.0, "step": 0.001, "tooltip": "audio2 starts this long before the end of audio1; the two are crossfaded there."}),
            }
        }

    RETURN_TYPES = ("AUDIO",)
    FUNCTION = "join"
    CATEGORY = "SwarmUI/audio"
    DESCRIPTION = "Appends audio2 to audio1 with a crossfade, so a cut in the middle of a loud sound does not click."

    def join(self, audio1, audio2, crossfade_seconds):
        first, second = audio1["waveform"], audio2["waveform"]
        fade = min(round(crossfade_seconds * audio1["sample_rate"]), first.shape[-1], second.shape[-1])
        start = first.shape[-1] - fade
        ramp = torch.linspace(0.0, 1.0, fade, dtype=first.dtype, device=first.device)
        mixed = first[..., start:] * (1.0 - ramp) + second[..., :fade] * ramp
        return ({"waveform": torch.cat((first[..., :start], mixed, second[..., fade:]), dim=-1), "sample_rate": audio1["sample_rate"]},)


NODE_CLASS_MAPPINGS = {"SwarmMiniMaxH3JoinSound": SwarmMiniMaxH3JoinSound}
NODE_DISPLAY_NAME_MAPPINGS = {"SwarmMiniMaxH3JoinSound": "MiniMax H3 Join Sound (crossfade)"}
