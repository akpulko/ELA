import argparse
import os
import sys
import wave

import numpy as np
import sherpa_onnx


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--model-dir", required=True)
    parser.add_argument("--data-dir", required=True)
    parser.add_argument("--output", required=True)
    args = parser.parse_args()
    text = sys.stdin.read().strip()
    if not text:
        raise ValueError("Kein Text für die Sprachausgabe erhalten.")

    model_dir = os.path.abspath(args.model_dir)
    config = sherpa_onnx.OfflineTtsConfig(
        model=sherpa_onnx.OfflineTtsModelConfig(
            kokoro=sherpa_onnx.OfflineTtsKokoroModelConfig(
                model=os.path.join(model_dir, "model.int8.onnx"),
                voices=os.path.join(model_dir, "voices.bin"),
                tokens=os.path.join(model_dir, "tokens.txt"),
                data_dir=os.path.abspath(args.data_dir),
                lang="de",
            ),
            num_threads=min(4, os.cpu_count() or 1),
        ),
    )
    if not config.validate():
        raise RuntimeError("Die lokale Kokoro-Konfiguration ist ungültig.")

    tts = sherpa_onnx.OfflineTts(config)
    audio = tts.generate(text, sid=0, speed=1.0)
    samples = np.asarray(audio.samples, dtype=np.float32)
    if samples.size == 0 or audio.sample_rate <= 0:
        raise RuntimeError("Kokoro hat keine gültige Tonspur erzeugt.")
    pcm = (np.clip(samples, -1.0, 1.0) * 32767).astype(np.int16)
    with wave.open(os.path.abspath(args.output), "wb") as wav:
        wav.setnchannels(1)
        wav.setsampwidth(2)
        wav.setframerate(audio.sample_rate)
        wav.writeframes(pcm.tobytes())
    return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except Exception as error:
        print(f"Kokoro-TTS-Fehler: {error}", file=sys.stderr)
        raise
