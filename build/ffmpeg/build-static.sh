#!/usr/bin/env bash
# Build inside a freshly extracted, unmodified ffmpeg-9.1 source directory.
# Requires a MinGW-w64 x86_64 GCC toolchain, NASM, POSIX shell and GNU make.
set -euo pipefail
export LC_ALL=C
export revision=9.1
export SOURCE_DATE_EPOCH=1795133900
test "$(cat RELEASE)" = 9.1
test "$(gcc -dumpmachine)" = x86_64-w64-mingw32
make --version | head -n 1
./configure \
    --target-os=mingw32 --arch=x86_64 --cc=gcc --cxx=g++ \
    --enable-static --disable-shared --disable-gpl --disable-nonfree --disable-version3 \
    --disable-autodetect --disable-network --disable-debug --disable-doc \
    --disable-pthreads --enable-w32threads \
    --disable-programs --enable-ffmpeg --disable-ffplay --disable-ffprobe \
    --disable-everything \
    --enable-indev=dshow,lavfi --enable-protocol=pipe \
    --enable-decoder=mjpeg,rawvideo,wrapped_avframe,pcm_s16le,pcm_s24le,pcm_s32le,pcm_u8,pcm_f32le,pcm_f64le \
    --enable-parser=mjpeg --enable-encoder=mjpeg,pcm_s16le,wrapped_avframe \
    --enable-muxer=mpjpeg,pcm_s16le,null \
    --enable-filter=color,drawbox,aevalsrc,anullsrc,select,scale,pad,setsar,format,aresample \
    --extra-ldflags='-static -static-libgcc -Wl,--no-insert-timestamp'
grep -q '^#define CONFIG_DSHOW_INDEV 1$' config_components.h
grep -q '^#define CONFIG_LAVFI_INDEV 1$' config_components.h
grep -q '^#define CONFIG_STATIC 1$' config.h
grep -q '^#define CONFIG_SHARED 0$' config.h
grep -q '^#define CONFIG_GPL 0$' config.h
grep -q '^#define CONFIG_VERSION3 0$' config.h
grep -q '^#define CONFIG_NONFREE 0$' config.h
make -j"${JOBS:-8}" ffmpeg.exe
./ffmpeg.exe -version
./ffmpeg.exe -L
