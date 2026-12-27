# FFmpeg video output

`FfmpegFrameSink` accepts ordered frame leases from the neutral coordinator and pipes packed RGBA into explicitly selected external FFmpeg/ffprobe executables. It composites straight alpha against a chosen background in linear light, then converts sRGB-compatible display input to tagged limited-range BT.709 video. The application can supply one frozen PCM track. The sink muxes it as PCM for raw AVI or AAC for MP4.

The product default is **H.265 software / constant quality / balanced speed**. H.264, AV1, uncompressed rawvideo and explicit NVENC selections remain available; no encoder silently falls back. Hardware support is demonstrated by encode + probe + full decode, not by appearing in an encoder list.

Typed options expose quality or single-pass target bitrate, codec-mapped speed presets, maximum bitrate and buffer, maximum keyframe interval, thread count, and a limited validated profile/level selection. Target bitrate does not promise an exact file size; scene changes may create additional keyframes. Frame dimensions, rational FPS, source interval and physics pre-roll come from `OfflineFramePlan`.

`FfmpegEncodingPreset.FromOptions` saves the portable encoding fields in ViewOutput's `ffmpeg` schema-1 envelope. `ToOptions(envelope, chosenOutputPath, plan)` strictly restores them and uses the existing encoder validation before execution. The preset omits output/tool paths, runtime timeout and computed metadata; the caller supplies its destination, and the existing default timeout applies unless explicitly changed afterward. Unknown providers/versions and invalid combinations fail without fallback. Presets live in the local ViewOutput library, not PMA.

Rawvideo uses AVI/BGR24; compressed output uses MP4/YUV420P and therefore requires even dimensions. Write to a same-directory unique temporary file, flush the encoder, verify codec/dimensions/FPS/count/color metadata and fully decode before publishing. Cancellation or failure preserves an existing destination. Cleanup errors must not hide the original failure.

`Timeout` defaults to two minutes for each write and separately for encoder finalization. After a successful encoder exit, validation gets a fresh budget of `Timeout` plus the encoded duration (frame count divided by the rational frame rate), capped at 24 hours. The budget covers frame counting, metadata checks and full video and optional audio decoding.

If **validation times out**, the export fails. The destination stays unchanged. The `TimeoutException` message and `Data["FfmpegUnverifiedPath"]` identify the unique `.partial` file beside the destination. Treat it as unverified. Keep a copy before investigating, and rerun `FfmpegToolchain.ValidateAsync` with the original plan and options before using it. Repeated abort or disposal leaves this file alone and still cleans up private PCM. Caller cancellation, encoder failure or timeout, and rejected validation follow normal temporary-file cleanup. No failure publishes a fallback output.

Set `MMD_FFMPEG_PATH` and `MMD_FFPROBE_PATH` for real codec tests. Keep tool identity, hashes, build configuration, license notices and verification output in a local validation directory outside the repository. See [third-party notices](../../THIRD_PARTY_NOTICES.md) before redistributing a particular tool build.
