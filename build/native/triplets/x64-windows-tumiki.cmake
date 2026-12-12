# Tumiki に同梱する libsndfile とコーデックの DLL を作るための vcpkg の triplet。
# x64-windows と同じ (DLL・動的 CRT) で、配布に使わない Debug は作らない。
set(VCPKG_TARGET_ARCHITECTURE x64)
set(VCPKG_CRT_LINKAGE dynamic)
set(VCPKG_LIBRARY_LINKAGE dynamic)
set(VCPKG_BUILD_TYPE release)
