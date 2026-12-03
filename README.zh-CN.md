# AutoCAD-CS 简体中文版（非官方）

在 [mihonder/AutoCAD-CS](https://github.com/mihonder/AutoCAD-CS) v1.1.0 基础上的本地化与可读性改造。原项目是一个跑在 Autodesk AutoCAD 里的 Counter-Strike 同人原型，界面原本只有俄语和英语。

## 改了什么

**1. 新增简体中文，并设为默认语言**

- `src/UiLanguage.cs`：`UiLanguage` 枚举增加 `Chinese`；`GameText.Pick(ru, en, zh)` 支持三语取值，中文缺省时回落到内置中英对照表。
- 语言菜单扩为三项：`1` 俄语 / `2` 英语 / `3` 中文（或按 `L` 打开语言菜单）。俄语仅在选择俄语时出现，英文/中文界面不会再混入西里尔字母。
- 汉化范围：HUD（生命、护甲、弹药、金钱、击杀）、购买菜单、回合准备与结算、击杀提示、死亡与观战提示、难度名称、机器人名称、观战平面图图例。

**2. 队友与敌人按队伍统一着色**

- 新增 `src/TeamColors.cs`：`Ally = 0x2F7BD8`（蓝）、`Enemy = 0xD8453A`（红），按原像素亮度做保明暗的混色，衣服褶皱和阴影不会被抹平。
- 线稿渲染（`Draft`，插件在 AutoCAD 中的实际渲染模式）单独走 `SketchTint`：剪影像素压暗、轮廓线提亮，黑底图纸上蓝红两队一眼可分。
- 计分板队伍标题与每行玩家名、观战平面图上的角色标记同步着色，HUD 左上角显示图例“蓝色—队友，红色—敌人”。

**3. 测试同步更新**

`tests/preview` 的语言检查扩展为三语覆盖（默认语言、菜单项、购买/观战/平面图文案），草稿检查由“角色必须单色”改为“角色必须落在队伍色相”，其余断言随默认语言改为中文。

## 安装

1. 从 [Releases](https://github.com/mihonder/AutoCAD-CS/releases) 取官方 v1.1.0 包并按原 README 安装。
2. 用本仓库编译出的 `AutoCADCS.dll` 覆盖以下目录中的同名文件（先备份）：
   - `%APPDATA%\Autodesk\ApplicationPlugins\CS16.bundle\Contents\2027\AutoCADCS.dll`
   - `%LOCALAPPDATA%\CS16\portable\<版本哈希>\2027\AutoCADCS.dll`
3. AutoCAD 里 `APPLOAD` 加载 `CS16.lsp`，命令行输入 `CS16`。

编译（Windows 目标可在任意平台交叉编译）：

```bash
dotnet build src/CadDustLab.csproj -f net10.0-windows -c Release -p:EnableWindowsTargeting=true
```

## 兼容性

与原项目一致：Autodesk 完整版 AutoCAD 2020–2027、Windows x64。不支持 AutoCAD LT、macOS、32 位，也不支持中望/浩辰/天正等第三方 CAD。

## 许可证与素材声明

本仓库不附 LICENSE，与上游一致。`THIRD-PARTY.txt` 的约定继续适用：这是同人原型，不是 Valve 或 Autodesk 的产品；Counter-Strike / Dust 2 的几何、角色与武器素材版权归各自权利方，不随本项目授予再分发权。本次改动仅涉及代码层（语言资源、队伍配色），不含新增素材。
