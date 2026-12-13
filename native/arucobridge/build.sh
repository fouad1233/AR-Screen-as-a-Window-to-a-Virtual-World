#!/bin/sh
# Builds arucobridge.dylib into the Unity project's Plugins folder.
# Needs a static OpenCV install (see notes.md): OPENCV_DIR defaults to ~/opencv-build/install.
set -e
cd "$(dirname "$0")"
OPENCV_DIR="${OPENCV_DIR:-$HOME/opencv-build/install}"
OUT=../../unity/Screen-as-Window/Assets/Plugins/macOS
mkdir -p "$OUT"
clang++ -std=c++17 -O2 -arch arm64 -shared \
  -install_name @rpath/arucobridge.dylib -Wl,-exported_symbol,'_ab_*' \
  -I"$OPENCV_DIR/include/opencv4" arucobridge.cpp \
  -L"$OPENCV_DIR/lib" -L"$OPENCV_DIR/lib/opencv4/3rdparty" \
  -lopencv_objdetect -lopencv_calib3d -lopencv_features2d -lopencv_flann -lopencv_imgproc -lopencv_core \
  -ltegra_hal \
  -lz -framework Accelerate \
  -o "$OUT/arucobridge.dylib"
echo "built $OUT/arucobridge.dylib"
