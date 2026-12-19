#!/bin/sh
set -eu
cd "$(dirname "$0")"
dest="${XDG_DATA_HOME:-$HOME/.local/share}"
app="$HOME/.local/opt/vpm-linux"
mkdir -p "$app" "$HOME/.local/bin" "$dest/applications"
cp -a ./app/. "$app/"
chmod +x "$app/vpm-linux"
ln -sfn "$app/vpm-linux" "$HOME/.local/bin/vpm-linux"
cat > "$dest/applications/vpm-linux.desktop" <<DESKTOP
[Desktop Entry]
Type=Application
Name=VPM Linux
GenericName=VaM Package Manager
Name[zh_CN]=VPM Linux 资源包管理器
Comment=Manage Virt-A-Mate VAR packages
Comment[zh_CN]=浏览预览、检查依赖、按需加载 VaM 资源包
Exec="$app/vpm-linux"
Icon=$app/icon.ico
Terminal=false
Categories=Game;
Keywords=VaM;VPM;VAR;Virt-A-Mate;
StartupNotify=true
DESKTOP
if command -v update-desktop-database >/dev/null; then update-desktop-database "$dest/applications" || true; fi
printf 'Installed %s\n' "$app/vpm-linux"
