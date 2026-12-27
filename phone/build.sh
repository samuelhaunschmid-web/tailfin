#!/usr/bin/env bash
# Builds the phone app, dist/Tailfin-<version>.apk, with the TV packages that
# ../build.sh put into dist/. Needs Docker and an Android SDK (tools/maui.sh).
#
#   phone/build.sh          for phones, signed with ~/.config/tailfin/release.keystore
#   phone/build.sh --debug  for the emulator on this computer
set -euo pipefail
cd "$(dirname "$0")/.."
version=$(cat VERSION)
for kind in wgt ipk; do
  [[ -f dist/Tailfin-$version.$kind ]] || { echo "run ./build.sh first" >&2; exit 1; }
done
project=Apps2Samsung.Mobile/Apps2Samsung.Mobile.csproj
if [[ ${1:-} == --debug ]]; then
  tools/maui.sh "dotnet build $project -c Debug -v q -clp:ErrorsOnly -p:EmbedAssembliesIntoApk=true -p:RuntimeIdentifier=android-x64"
  cp phone/Apps2Samsung.Mobile/bin/Debug/net10.0-android/android-x64/org.tailfin.phone-Signed.apk "dist/Tailfin-$version-debug.apk"
  exit
fi

# Android only updates an app that is signed with the same key: whoever loses
# it can't publish updates any more.
keys=$HOME/.config/tailfin
if [[ ! -f $keys/release.keystore ]]; then
  mkdir -p -m 700 "$keys"
  # Twice: the signing tool wants a line for the keystore and one for the key.
  password=$(od -An -N24 -tx1 /dev/urandom | tr -d ' \n')
  (umask 077; printf '%s\n%s\n' "$password" "$password" > "$keys/password")
  PHONE_KEYS=$keys tools/maui.sh 'umask 077; keytool -genkeypair -keystore /keys/release.keystore -storetype PKCS12 \
    -alias tailfin -keyalg RSA -keysize 4096 -validity 20000 -dname CN=Tailfin -storepass:file /keys/password'
  echo "== Made a new signing key in $keys: keep a copy of that directory somewhere safe"
fi
# From scratch: after a failed signing, the next build would take the unsigned file for the signed one.
rm -rf phone/Apps2Samsung.Mobile/{bin,obj}/Release
PHONE_KEYS=$keys tools/maui.sh "dotnet publish $project -f net10.0-android -c Release -v q -clp:ErrorsOnly -p:RuntimeIdentifier=android-arm64 \
  -p:AndroidPackageFormat=apk -p:AndroidKeyStore=true -p:AndroidSigningKeyStore=/keys/release.keystore \
  -p:AndroidSigningKeyAlias=tailfin -p:AndroidSigningStorePass=file:/keys/password -p:AndroidSigningKeyPass=file:/keys/password"
cp phone/Apps2Samsung.Mobile/bin/Release/net10.0-android/android-arm64/publish/org.tailfin.phone-Signed.apk "dist/Tailfin-$version.apk"
ls -lh "dist/Tailfin-$version.apk"
