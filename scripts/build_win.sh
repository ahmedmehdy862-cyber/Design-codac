#!/bin/bash
# DesignCodec Windows build via llvm-mingw (x64 + x86)
set -e
cd "$(dirname "$0")/.."
ROOT=$PWD
MINGW=$ROOT/deps/llvm-mingw-msvcrt/bin
export PATH="$MINGW:$PATH"
PSD_SRCS=$(ls deps/psd_sdk/src/Psd/*.cpp | grep -v -e NativeFile_Mac -e 'PsdNativeFile\.cpp' -e NativeFile_Linux)

build_arch() {
  local TRIPLE=$1   # x86_64-w64-mingw32 or i686-w64-mingw32
  local ARCH=$2     # x64 or x86
  local PDFDIR=$3   # deps/pdfium/win-x64 or win-x86
  local OUT=dist/DesignCodec-$ARCH
  echo "===== building $ARCH ($TRIPLE) ====="
  mkdir -p build/lunasvg-win-$ARCH $OUT

  # lunasvg cross build
  cat > build/toolchain-$ARCH.cmake <<EOF
set(CMAKE_SYSTEM_NAME Windows)
set(CMAKE_C_COMPILER $TRIPLE-clang)
set(CMAKE_CXX_COMPILER $TRIPLE-clang++)
set(CMAKE_RC_COMPILER $TRIPLE-windres)
set(CMAKE_FIND_ROOT_PATH $ROOT/deps/llvm-mingw-msvcrt/$TRIPLE)
EOF
  cmake -S deps/lunasvg -B build/lunasvg-win-$ARCH \
    -DCMAKE_TOOLCHAIN_FILE=$ROOT/build/toolchain-$ARCH.cmake \
    -DBUILD_SHARED_LIBS=OFF -DLUNASVG_BUILD_EXAMPLES=OFF -DCMAKE_BUILD_TYPE=Release > /dev/null
  cmake --build build/lunasvg-win-$ARCH -j8 > /dev/null
  local LUNA=build/lunasvg-win-$ARCH
  local PLUTO=$LUNA/plutovg
  [ -f "$LUNA/liblunasvg.a" ] || { echo "lunasvg $ARCH build failed"; exit 1; }
  local PLUTOLIB=$PLUTO/libplutovg.a
  [ -f "$PLUTOLIB" ] || PLUTOLIB=$LUNA/libplutovg.a

  # shell extension DLL
  $TRIPLE-clang++ -std=c++17 -O2 -shared -o $OUT/DesignCodecShell.dll \
    src/win/shell/shell.cpp src/win/shell/shell.def \
    src/common/bitmap.cpp src/common/psdthumb.cpp src/common/psdcomp.cpp \
    src/common/epsprev.cpp src/common/svgdec.cpp src/common/aipdf.cpp \
    src/win/wicutil.cpp \
    $PSD_SRCS \
    -Isrc/common -Ideps/psd_sdk/src -Ideps/psd_sdk/src/Psd -DLUNASVG_BUILD_STATIC \
    -Ideps/lunasvg/include -I$PDFDIR/include -Ideps \
    $LUNA/liblunasvg.a $PLUTOLIB \
    -lole32 -loleaut32 -luuid -lwindowscodecs -lgdi32 -lshlwapi \
    -static -w
  echo "  shell dll: $(du -h $OUT/DesignCodecShell.dll | cut -f1)"

  # app icon resource
  $TRIPLE-windres src/win/appicon.rc -O coff -o build/appicon-$ARCH.res

  # converter
  $TRIPLE-clang++ -std=c++17 -O2 -municode -o $OUT/DesignCodecConverter.exe \
    src/win/converter/converter.cpp \
    build/appicon-$ARCH.res \
    src/common/bitmap.cpp src/common/psdthumb.cpp src/common/psdcomp.cpp \
    src/common/epsprev.cpp src/common/svgdec.cpp src/common/aipdf.cpp \
    src/common/psdwrite.cpp src/common/imgdec.cpp \
    src/win/wicutil.cpp \
    $PSD_SRCS \
    -Isrc/common -Ideps/psd_sdk/src -Ideps/psd_sdk/src/Psd -DLUNASVG_BUILD_STATIC \
    -Ideps/lunasvg/include -I$PDFDIR/include -Ideps \
    $LUNA/liblunasvg.a $PLUTOLIB \
    -lole32 -loleaut32 -luuid -lwindowscodecs -lgdi32 -lshlwapi -lshell32 -lshlwapi \
    -static -w
  echo "  converter: $(du -h $OUT/DesignCodecConverter.exe | cut -f1)"

  # installer / uninstaller (same binary, name decides); two flavors:
  #   B = native handler registration (default)
  #   A = precompiled managed bridge + manual registry (BRIDGE_MANAGED)
  $TRIPLE-clang++ -std=c++17 -O2 -municode -o $OUT/Install-DesignCodec.exe \
    src/win/register/register.cpp \
    build/appicon-$ARCH.res \
    -lshell32 -lshlwapi -luser32 -ladvapi32 -lole32 -luuid -lgdi32 -static -w
  cp $OUT/Install-DesignCodec.exe $OUT/Uninstall-DesignCodec.exe

  OUTA=dist/DesignCodec-A-$ARCH
  mkdir -p $OUTA
  $TRIPLE-clang++ -std=c++17 -O2 -municode -DBRIDGE_MANAGED -o $OUTA/Install-DesignCodec.exe \
    src/win/register/register.cpp \
    build/appicon-$ARCH.res \
    -lshell32 -lshlwapi -luser32 -ladvapi32 -lole32 -luuid -lgdi32 -static -w
  cp $OUTA/Install-DesignCodec.exe $OUTA/Uninstall-DesignCodec.exe
  cp $OUT/DesignCodecShell.dll $OUT/DesignCodecConverter.exe $PDFDIR/bin/pdfium.dll $OUTA/
  cp build/bridge/bin/Release/net48/RawiPreviewShell.dll $OUTA/ 2>/dev/null || \
    cp src/win/register/RawiPreviewShell.dll $OUTA/

  # pdfium runtime
  cp $PDFDIR/bin/pdfium.dll $OUT/
  echo "  pdfium: $(du -h $OUT/pdfium.dll | cut -f1)"
}

build_arch x86_64-w64-mingw32 x64 deps/pdfium/win-x64
build_arch i686-w64-mingw32 x86 deps/pdfium/win-x86
echo "===== all builds done ====="