"""Writes fixtures.json: what FoleyExtension's director_dialogue.build_dialogue_prompt (the ComfyUI "Dialogue Line
Builder - MiniMax H3" node) returns for each case below. dialogue_parity.test.mjs checks that the MiniMax H3 Dialogue
helper in MiniMaxH3References/Assets/minimax_h3_prompt_references.js returns the same text.

usage: python make_fixtures.py <path to FoleyExtension>   (use a ComfyUI venv python)
"""
import json
import os
import sys

sys.path.insert(0, os.path.abspath(sys.argv[1]))
import director_dialogue as dd  # noqa: E402

CASES = [
    ("one speaker, defaults (text-only fields)", {}),
    ("two speakers on camera, stress, scene and sound", {
        "line": "We leave *tonight*. Pack light.", "delivery": "low, urgent, almost a whisper",
        "character": "a man in his fifties with a grey beard and a worn leather jacket",
        "scene": "two men wait at a rain-soaked bus stop at night, lit by a flickering street lamp",
        "sound_effects": "steady rain on the shelter roof, a distant car passing",
        "line_2": "And go where? This is *home*.", "delivery_2": "tired, then angry on the last word",
        "character_2": "a young man in a dark hoodie"}),
    ("off-screen voice-over, close-up camera", {
        "line": "Fresh roast. Ready *before* you are.", "delivery": "bright and confident, a smile in the voice",
        "speaker_mode": dd.VOICE_OVER, "camera": dd.CAMERA_CLOSE, "sound_effects": "coffee pouring, a soft cafe murmur"}),
    ("@audio1 voice reference (six sections)", {
        "line": "Welcome back to the workshop. Today we *build* the frame.", "delivery": "",
        "character": "a carpenter in a flannel shirt", "voice_source": "@audio1 voice reference"}),
    ("@image1 look + @audio1 voice, second speaker @image2 look", {
        "line": "You kept the old map?", "look_source": "@image1 look reference", "voice_source": "@audio1 voice reference",
        "line_2": "Every *single* line of it.", "look_source_2": "@image2 look reference", "character_2": "an old sailor",
        "camera": dd.CAMERA_PUSH}),
    ("non-English: Japanese line", {
        "line": "おはようございます。今日は*新しい*ものをお見せします。", "language": "Japanese", "delivery": "calm and polite"}),
    ("non-English: Spanish two speakers", {
        "line": "¿Has visto mi *llave*?", "language": "Spanish", "line_2": "Está en la mesa, como siempre.",
        "speaker_mode_2": dd.VOICE_OVER}),
    ("Arabic line, scene camera", {
        "line": "مرحبا بكم في *مدينتنا* الجميلة", "language": "Arabic", "camera": dd.CAMERA_SCENE,
        "scene": "a man walks through an old market at dusk while the camera tracks beside him"}),
    ("voice-over with a look reference (lips stay closed)", {
        "line": "I never said goodbye.", "look_source": "@image1 look reference", "speaker_mode": dd.VOICE_OVER,
        "character": "a man standing at a window"}),
    ("text-only format drops the references", {
        "line": "Hello there.", "voice_source": "@audio2 voice reference", "look_source": "@image3 look reference",
        "prompt_format": dd.FORMAT_TEXT, "extra_prompt": "Warm tungsten light from a desk lamp."}),
    ("extra prompt cites @image1 in auto mode", {
        "line": "Ready when you are.", "extra_prompt": "  The man wears the jacket from @image1.  "}),
    ("long line: over 15 s warning", {
        "line": " ".join(["This sentence keeps going so that the planner suggests a very long clip."] * 6)}),
    ("whitespace and placeholders", {
        "line": "  First line\n\nsecond   part\u00a0with\u3000spaces  ", "delivery": "N/A", "character": "none",
        "scene": "  a quiet kitchen;  ", "sound_effects": "-", "line_2": "   ", "extra_prompt": "\n"}),
    ("references format forced, no citation", {"line": "Hold still.", "prompt_format": dd.FORMAT_REFERENCES,
                                               "delivery": "firm."}),
    ("error: <d> tag in the line", {"line": "<d>[English] hi</d>"}),
    ("error: both speakers use @audio1", {"line": "A.", "line_2": "B.", "voice_source": "@audio1 voice reference",
                                          "voice_source_2": "@audio1 voice reference"}),
]

fixtures = []
for name, args in CASES:
    entry = {"name": name, "args": args}
    try:
        prompt, preview, seconds = dd.build_dialogue_prompt(**args)
        entry["expected"] = {"prompt": prompt, "preview": preview, "suggestedSeconds": seconds,
                             "frames": dd.h3_frames_for_seconds(seconds)}
    except ValueError as error:
        entry["error"] = str(error)
    fixtures.append(entry)

out = os.path.join(os.path.dirname(os.path.abspath(__file__)), "fixtures.json")
with open(out, "w", encoding="utf-8", newline="\n") as handle:
    json.dump(fixtures, handle, ensure_ascii=False, indent=1)
    handle.write("\n")
print(f"wrote {len(fixtures)} cases to {out}")
