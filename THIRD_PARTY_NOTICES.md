# Herkunft und Lizenzen

Diese eigenstaendige Windows-Anpassung basiert auf [echobrain-de/blitztext](https://github.com/echobrain-de/blitztext), MIT, Copyright 2026 echobrain-de. Die urspruengliche Idee stammt von [Christoph Magnussen / Blackboat](https://github.com/cmagnussen/blitztext-app). Keine offizielle Windows-Version von Blackboat, keine behauptete Unterstuetzung durch die urspruenglichen Autoren. Die originale LICENSE bleibt erhalten.

- Whisper-Code und Modellgewichte: OpenAI, MIT, `licenses/Whisper-MIT.txt`.
- GGML-Modellkonvertierung / whisper.cpp: ggml-org und Mitwirkende, MIT, `licenses/whisper.cpp-MIT.txt`. Modelle kommen aus `ggerganov/whisper.cpp` auf Hugging Face; die erwarteten SHA256-Werte stehen in `models.json`.
- Whisper.net: sandrohanea und Mitwirkende, MIT, `licenses/Whisper.net-MIT.txt`.
- CUDA-Unterstuetzung: Whisper.net.Runtime.Cuda.Windows 1.9.1. Zusaetzliche NVIDIA CUDA Runtime-/cuBLAS-DLLs werden fuer die lokale GPU-Einrichtung aus offiziellen NVIDIA-Redistributables separat geladen, siehe GPU.md. Fuer diese proprietaeren Komponenten gelten die jeweiligen NVIDIA-Lizenztexte im Downloadarchiv; sie sind nicht durch die MIT-Lizenz dieses Repos abgedeckt. Dieses Quellcodeupdate veroeffentlicht kein neues GPU-Release-ZIP.
- NAudio: Mark Heath und Mitwirkende, MIT, `licenses/NAudio-MIT.txt`.
- Die nachgeladene Sprechererkennung nutzt sherpa-onnx (Apache-2.0), ONNX Runtime (MIT), pyannote segmentation-3.0 (MIT) und NVIDIA TitaNet-Large (CC BY 4.0). Herausgeber, Konvertierungen und Lizenzlinks stehen in [SOURCES.txt](tools/SpeakerDiarization/SOURCES.txt).
- Mitgelieferte .NET-Laufzeit: Die LICENSE- und ThirdPartyNotices-Dateien im veroeffentlichten App-Verzeichnis gelten zusaetzlich.

Die Installation laedt bei Bedarf .NET SDK und Microsoft Visual C++ Redistributable von Microsoft. Fuer Microsoft-Komponenten gelten die jeweiligen mitgelieferten Lizenzbedingungen. Das Release-ZIP enthaelt keine persoenlichen Einstellungen, Schluessel, Aufnahmen oder Transkripte.
