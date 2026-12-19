# VPM Linux 0.6.6 · 中文桌面版

从 [gicstin/VPM v0.6.6](https://github.com/gicstin/VPM/tree/v0.6.6) 移植。Linux 版复用 VarMetadata、DependencyVersionInfo、DependencyGraph，加入按实际文件路径构建依赖图的选项。使用 Avalonia、.NET 8 和系统 ZIP 库重写 WPF 界面、扫描、缩略图和文件操作。包含与金橡木教程中相同用途的排除筛选，中文文案在此分支独立实现。

## 运行

Linux x86-64 桌面需要 glibc、X11 或 XWayland、Fontconfig 和中文字体。预编译包自带 .NET，解压后运行 `./install.sh`，在应用菜单搜索 **VPM Linux**。也可直接执行 `./app/vpm-linux`。管理器原生运行，游戏仍使用自己的 Wine 或 Proton 配置。

首次启动选择含有 AddonPackages 的游戏根目录。扫描和预览仅读取游戏目录。缓存、设置和移动记录遵循 XDG 目录约定，默认分别保存在 `~/.cache/vpm-linux`、`~/.config/vpm-linux`、`~/.local/state/vpm-linux`。可在关闭管理器后给 settings.json 的 LutrisId 填写本机 Lutris 的整数游戏 ID，启用启动按钮。切换游戏目录会清除该 ID。

## 使用

1. 绿色表示文件在 AddonPackages，蓝色表示在 AllPackages，橙色提示异常或同名。已加载指文件位置，游戏内是否启用还取决于 VaM 设置。列表支持 Ctrl 和 Shift 多选，按包名、日期、大小、依赖、被依赖或缺失数排序。筛选中的日期是修改时间。
2. 选择「服装」并打开「排除类型」，点击「排除当前类型以外的所有类型」，再应用即可筛选纯服装包。类型由压缩包内路径推断，可能受作者命名影响。
3. 右栏支持多包合并预览、按类型显示、点图放大、查看文件树和说明。默认隐藏贴图目录和大于 4 MiB 的图片，可切换到「所有图片」。单个预览或元数据条目上限 16 MiB，图片解码还限制像素数量。
4. 双击依赖或被依赖项可跳转。解析 meta.json 的嵌套依赖，指定版本要求精确匹配，latest 和 minN 选符合条件的最高可读版本。同名且版本相同的多个文件不自动择一。缺少依赖包含未找到、无法解析、版本不符或无法唯一定位的项目。此结果不等于游戏实际报错。
5. 退出 VaM，选中暂时不用的包，点击「卸载」并核对确认框。右下角「全部卸载…」会一次把所有已加载的 VAR 移入仓库，包括当前筛选隐藏的包，无需全选。程序按需创建 AllPackages，保留相对子目录。选中仓库中的包点「加载含依赖」会递归带回库中能找到的依赖。也可对已加载包补齐仓库中的依赖。缺包不会自动联网下载。
6. 「移动到」可选择同一文件系统的目录。移出两个扫描目录后包会从列表消失。操作使用 Linux renameat2 的禁止覆盖模式，跳过符号链接，卸载时读取异常的包和不同子目录下的同名包也能原样移入仓库。若目标路径已被占用，将中止整批操作。直接加载或移到其他目录仍需先处理异常包与同名包。失败时尝试回退，保留最近一批移动记录，可用「撤销上次移动」恢复。路径、大小或修改时间不符会中止。跨盘移动、覆盖和永久删除均不支持。

**无被依赖仅代表已解析的包元数据中没有匹配引用。** 存档、脚本、预设或无法读取的包仍可能用到这些资源。扫描检查 ZIP 目录和元数据，不做全包 CRC 验证。此版本未移植 Windows 版的 Hub 下载、VPB、纹理优化、重新打包等扩展功能。

## 构建和测试

在仓库 Linux 目录使用 .NET 8 SDK。

```sh
dotnet publish -c Release -r linux-x64 --self-contained true -o ./bin/app
cp ../icon.ico ./bin/app/
cp install.sh ../LICENSE README.md ./bin/
./bin/app/vpm-linux --self-test /tmp
./bin/app/vpm-linux --scan "/path/to/VaM"
./bin/app/vpm-linux --report "/path/to/VaM" issues.tsv
./bin/install.sh
```

自检在指定父目录内创建临时测试库，涵盖缓存、循环依赖、版本匹配、重名冲突、含异常包的整批卸载、失败回退和撤销。命令行报告要求输出路径尚不存在。可用 `vpm-linux "/path/to/VaM"` 临时指定游戏目录。

原项目作者 gicstin。此 Linux 移植和修改沿用 [CC BY-NC-SA 4.0](https://creativecommons.org/licenses/by-nc-sa/4.0/)，参见根目录 LICENSE。Avalonia、SkiaSharp、.NET 及其依赖适用各自许可。
