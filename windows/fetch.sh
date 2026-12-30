#!/bin/bash
# Fetches the models that are too big for the repository. They go into the app.
set -e
cd "$(dirname "$0")"
mkdir -p fetched
from=https://github.com/k2-fsa/sherpa-onnx/releases/download
curl -sfL --retry 3 -o fetched/speaker.onnx $from/speaker-recongition-models/3dspeaker_speech_campplus_sv_en_voxceleb_16k.onnx
curl -sfL --retry 3 -o fetched/words.tar.bz2 $from/asr-models/sherpa-onnx-moonshine-tiny-en-int8.tar.bz2
tar xjf fetched/words.tar.bz2 -C fetched
cd fetched
words=sherpa-onnx-moonshine-tiny-en-int8
mv $words/preprocess.onnx words_hear.onnx
mv $words/encode.int8.onnx words_encode.onnx
mv $words/uncached_decode.int8.onnx words_decode.onnx
mv $words/tokens.txt words_tokens.txt
rm -r $words words.tar.bz2
sha256sum -c ../fetched.sha256
