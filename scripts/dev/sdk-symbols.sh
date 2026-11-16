#!/usr/bin/env bash
# Search the iPhoneOS SDK's private-framework symbol lists (run inside WSL).
#   wsl bash scripts/dev/sdk-symbols.sh   (pattern: edit SK_PAT default below; wsl mangles | in arguments)
pat="${SK_PAT:-blank|backlight|lockdevice|dim|screenon|screenoff|sleep|setscreen|lockbutton|DisplayServices}"
sdk="$HOME/theos/sdks/iPhoneOS9.3.sdk/System/Library/PrivateFrameworks"
[ $# -eq 0 ] && set -- BackBoardServices SpringBoardServices GraphicsServices
for f in "$@"; do
  echo "== $f"
  grep -o '_[A-Za-z0-9_]*' "$sdk/$f.framework/$f.tbd" | sort -u | grep -i -E "$pat" | tr '\n' ' '
  echo
done
