# Local AI runtime provenance

- Python 3.12.10 Windows AMD64: `python.txt`, copied from the embedded runtime distribution.
- NumPy 2.2.6: `numpy.txt`, including its bundled third-party notices.
- ONNX Runtime 1.23.2: `onnxruntime.txt` and `onnxruntime-third-party.txt`.
- `libriichi.pyd`: SHA-256 `3267cc2fc76b4b6adec3b3802905f17656b73bcec5e9717df182ee76b0eac076`; built from [Mortal commit 0cff2b52982be5b1163aa9a62fb01f03ce91e0d2](https://github.com/Equim-chan/Mortal/tree/0cff2b52982be5b1163aa9a62fb01f03ce91e0d2) (AGPL-3.0-or-later). `encoder-source.zip` includes this source, locked vendored Rust dependencies, dependency license metadata, and the build recipe; toolchain license texts are included separately and in the archive. A real game compared 58 seat-scoped requests with the previously tested encoder and found no feature, mask, or selected-action differences. The previous precompiled binary is not shipped.
- The supplied 1300-step model is identified by SHA-256 `9f97e0ef68346ffa147ed3f6b6fa22675e4a503d5f6c1c5d6e4b66630ffe41b0`; its full training-data and model-rights provenance has not been independently verified.

The staging whitelist includes the Python embedded runtime, `libriichi`, NumPy and ONNX Runtime. It excludes the unrelated `mortal_ini` experiment and its distribution metadata. `runtime-inputs.json` records every staged file and its input hash. The whitelist and tests establish the tested closure for the exercised worker paths, not a claim that every license or unexercised dynamic dependency has been conclusively resolved.

The model's training-data and rights provenance remains unverified; this notice records the known inputs and is not a determination of distribution rights.
