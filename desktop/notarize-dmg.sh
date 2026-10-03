#!/bin/sh
# electron-builder signs and notarises the .app but leaves the .dmg around it unsigned.
# Sign, notarise and staple each DMG so the download itself passes Gatekeeper.
set -eu
IDENTITY="Developer ID Application: Adam Coulter (8S8KDFR38A)"
for dmg in dist/*.dmg; do
  echo "==> $dmg"
  codesign --sign "$IDENTITY" --timestamp "$dmg"
  xcrun notarytool submit "$dmg" --keychain-profile AC_NOTARY --wait
  xcrun stapler staple "$dmg"
  spctl -a -t open --context context:primary-signature -vv "$dmg"
done
