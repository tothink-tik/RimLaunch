# RimLaunch · 边缘领航

[下载 Windows x64 版](https://github.com/tothink-tik/RimLaunch/releases/latest) · [English](#english) · [Русский](#русский) · [本地构建](#开发与验证) · [MIT](LICENSE)

RimLaunch 是一个独立的 Windows 环世界启动器。左边挑选模组，右边调整加载顺序，先看依赖、冲突和存档差异，再决定是否应用。可以用内置排序，也可以接入你自己的 AI，通过 MCP 接收待确认的建议。

![RimLaunch 启航页，使用演示数据](docs/home.png)

## 快速开始

1. 从 [Releases](https://github.com/tothink-tik/RimLaunch/releases) 下载所需版本的 Windows x64 ZIP。解压到可写文件夹，双击 `RimLaunch.exe`。GitHub 自动生成的 Source code 压缩包是源码。
2. 确认游戏和用户数据目录。自动检测失败时可以手动选择游戏程序。
3. 在「模组」页加载游戏方案，或拖动左右两栏调整顺序。用「检查问题」核对结果。点击「应用更改」或启动游戏才会写入加载列表。
4. 升级时先退出启动器和正在运行的 MCP 服务。保留 `launcher-data`，将压缩包中的程序与文档更新到原目录。更换目录后请重新复制 MCP 连接配置。

适用于 Windows 10 2004 或更高版本的 x64 系统。发行包包含 .NET 运行库，首次启动需要解包。内置工坊使用 Edge WebView2 Runtime。游戏本体需自行安装。

## Nexus Mods 下载与文件核对

从 0.8.0 开始，选择「Nexus」，输入环世界模组名、N 网编号或模组链接。也可在模组列表中右键选择「在 Nexus 搜索」。只有主动浏览或搜索才打开官网。登录后按页面提示选择 Files → Manual Download。每次下载一个文件，可以取消，切换启动器页面不会丢失会话。若网页验证或第三方登录遇到问题，用浏览器下载后从本机导入。

- 下载目录是 `launcher-data/nexus-downloads`，右栏列出最近 100 个压缩包。支持 ZIP、7z、RAR，每个文件最大 1 GiB。ZIP 直接点「预览安装」，7z 和 RAR 先解压再选「已解压目录」。不接管 nxm 协议，不需要 API 密钥。
- 一个包只导入一份含 `About/About.xml` 的模组，解压后最多 15,000 项、1 GiB。安装前核对来源、版本、DLL 数量与哈希。确认后复核文件，在游戏的 Mods 下新建本地目录，默认停用。相同 Package ID、当前加载列表里已有的 ID 或游戏运行中都会阻止安装。请在「模组」页自行启用、排序并检查依赖。
- 从下载栏或设置页选择「核对文件」，可以粘贴发布方提供的 64 位 SHA-256。设置页的「核对启动器」检查当前运行的 EXE。ZIP、EXE 和解压目录使用不同的指纹。用来核对下载的哈希值请从独立可信的渠道取得。
- 点击「查询 VirusTotal」会用默认浏览器打开现有[哈希报告](https://docs.virustotal.com/docs/searching)。启动器只将哈希放入查询链接，不上传文件。没有报告时结果未知。哈希一致或未检出威胁都无法保证文件安全。DLL 可在游戏加载模组时运行代码，请谨慎选择来源。
- 内置浏览器依赖 WebView2，Nexus 会话和缓存位于 `launcher-data/nexus-webview2`。使用后可在官网退出账号。下载需遵守站方的登录、权限及等待要求。不要公开整个 `launcher-data`。

- 运行前可用 PowerShell 的 `Get-FileHash -Algorithm SHA256 -LiteralPath .\RimLaunch-0.8.0-Windows-x64.zip` 核对压缩包。已有源码时，运行 `.\scripts\verify-release.ps1 -Archive .\RimLaunch-0.8.0-Windows-x64.zip | Format-List` 可同时列出 ZIP 和包内两个 EXE 的哈希与查询链接。命令不解压、不运行程序、不联网。

## English

In 0.8.0, open Nexus and use Files → Manual Download. If the site requires an external login, download in your browser and import the ZIP. Extract 7z and RAR first. Preview metadata, DLLs and SHA-256 before installing. New mods remain disabled. Verify file compares hashes locally. Only a click on the VirusTotal button opens a public report URL containing the digest. No file is uploaded. Missing reports mean unknown risk.

Download the Windows x64 ZIP from [Releases](https://github.com/tothink-tik/RimLaunch/releases/latest), extract it into a writable folder and run `RimLaunch.exe`. Select **English** from the globe menu in the top-right corner. Verify the installation and save folders. Drag mods between the two lists, review dependencies and select **Apply changes** to write your order.

The local MCP server is optional. AI proposals are reviewed in the launcher. Log excerpts require separate permission. Keep `launcher-data` when upgrading and never share the folder. [English preview](docs/home-en.png)

## Русский

В версии 0.8.0 откройте Nexus и выберите Files → Manual Download. При проблемах со входом скачайте ZIP в браузере и импортируйте его. Сначала распакуйте 7z и RAR. Проверьте описание, DLL и SHA-256 перед установкой. Новые моды останутся выключенными. Сравнение хешей выполняется локально. По кнопке VirusTotal открывается страница с хешем, сам файл не отправляется. Если отчёта нет, результат неизвестен.

Скачайте ZIP для Windows x64 в разделе [Releases](https://github.com/tothink-tik/RimLaunch/releases/latest), распакуйте в папку с правом записи и запустите `RimLaunch.exe`. Нажмите на глобус справа вверху и выберите **Русский**. Проверьте папки игры и сохранений. Перетащите моды из левого списка в правый, проверьте зависимости и нажмите **Применить**.

Локальный сервер MCP подключается по желанию. Изменения от ИИ требуют вашего подтверждения. Для фрагментов журнала нужно отдельное разрешение. При обновлении сохраните папку `launcher-data` и не передавайте её другим людям. [Русский интерфейс](docs/home-ru.png)

## 繁體中文

0.8.0 可從 Nexus 的 Files → Manual Download 下載檔案，也能匯入本機 ZIP 或解壓縮後的資料夾。預覽後確認安裝，模組預設停用。可在設定中比對 SHA-256，按下查詢才會在瀏覽器開啟 VirusTotal 雜湊報告，不會上傳檔案。

從 [Releases](https://github.com/tothink-tik/RimLaunch/releases/latest) 下載 Windows x64 壓縮檔，解壓縮後執行 `RimLaunch.exe`。點選右上角的地球圖示，選擇「繁體中文」。請先檢查遊戲與存檔目錄，再套用模組順序。升級時請保留 `launcher-data`。

## 切换界面语言

点标题栏右上角的地球图标，可在简体中文、繁體中文、English 和 Русский 之间切换。关闭并重新打开后会记住选择。切换无需联网，不会重新扫描、重置搜索、应用模组或刷新 Steam 页面。请先完成或关闭正在预览的操作，再切换语言。

偏好保存在 `launcher-data/language.json`。英文和俄语使用内置词表，繁體中文由 Windows 本地转换并调整常用词。网页显示语言、介绍译文和游戏本身的语言各自独立。作者提供的模组名称、存档名、原始日志、AI 的回复保留原文。部分底层错误、动态诊断和第三方组件提示可能仍显示原语言。

## 模组管理与排错

- 在双栏中右键一个或多个模组，可收藏、分组、锁定已启用项的相对次序。单选时可加个人备注作为搜索别名。标记按 Package ID 保存到 `launcher-data/mod-marks.json`。分类与汉化候选根据文件和声明推断，需核实实际覆盖情况。
- 启用模组时会检查间接前置，停用时可预览受影响的下游模组。「补齐前置」只处理已安装项。「智能排序」按作者声明和相对锁定尽量保留原顺序。缺失依赖、冲突和循环需要单独处理。预览通过后可采用到待应用列表，用 Ctrl+Z 或 Ctrl+Y 撤销、重做加载列表编辑。
- 「整合包」可导出与导入 `.rimpack.json`。文件含版本、顺序、名称、ID、工坊编号、分组与锁定标记。分享前请核对分组名称。模组本体、备注、存档和路径不在清单里。导入预览会列出差异和缺失项，仍需玩家自行核对及订阅。
- 冻结工坊版本会在游戏的 `Mods` 下创建本地副本，保留原订阅，不会覆盖已有本地文件。工坊和本地可能出现相同 Package ID，请在游戏中核对实际加载来源。移出冻结副本会将它存到游戏目录 `.rimlaunch-frozen-history`。
- 在「报错」中点「深度检查」可读取已启用模组的 XML 定义和程序集元数据，不会执行模组代码。「全库模拟」假设同时启用所有已发现模组，实际顺序保持不变。文件重复或引用未找到都只是排查线索，覆盖补丁、版本目录和运行时生成内容可能造成误报。
- 「安全排错」使用独立数据目录进行试跑，每轮由玩家确认启动和是否复现。试跑与原配置仍共用模组文件和游戏安装，避免用重要存档排错。二分法可能漏掉跨组冲突，请结合日志复核。
- 首页运行报告展示约每 4 秒采集的内存样本、退出码和日志摘要。首个窗口出现的时间无法代表进入主菜单的时间，内存峰值可能漏掉短暂尖峰。记录在 `launcher-data/runs`，最近 30 条可在启动器中查看。

## 常用功能

- 启航：显示当前启动配置、最近存档、游戏版本和模组数量；启动前检查缺失文件、依赖与声明冲突，备份有变化的存档，再应用待生效的模组顺序并启动。游戏退出后恢复窗口。
- 启动配置：将游戏目录、用户数据目录、工坊目录、附加参数、模组顺序与备份偏好绑定为一套配置。左侧选择配置，设置页可重命名、保存、另存为独立配置或共享目录配置；移除配置仅移除记录，保留数据。
- 模组：左栏可用、右栏已启用与加载顺序；两栏独立搜索；Ctrl / Shift 多选，双击、箭头或拖放添加/移除；右栏拖放排序、置顶/置底、Alt+上下键移动，Core 必须保留。选中工坊模组后，底部直接显示官方详情网页，旁边可阅读和翻译介绍；无需切换页面或弹出窗口。右侧整页滚动条允许向下查看详情，「应用更改」固定在底部。
- AI / MCP：让玩家自己的 AI 读取当前待应用列表与模组声明规则，校验并提交排序建议。启动器展示理由、前后位置和校验结果，支持采用、撤销与忽略；最后仍通过原有「应用更改」流程写入游戏。
- 方案：自动读取游戏 `ModLists` 下的 `.rml` 和 Mod Manager `.xml`，也可导入其他位置的方案。新方案保存为游戏可读的 `.rml`。载入只更改待应用列表，点击「应用更改」或「启动环世界」才会备份并写入游戏。
- 工坊与商店：内置 Microsoft WebView2 面板，搜索 Steam 创意工坊、浏览详情、前进后退和重试；新增环世界商店入口、Steam 中文/English 切换，以及右侧介绍阅读与翻译。切换功能页保留同一个浏览器与滚动位置，Cookie/缓存保存在本地。登录和订阅由用户在 Steam 页面完成，下载由 Steam 客户端处理；下载完成后刷新模组。
- 介绍翻译：本地模组介绍、工坊模组详情和商店「关于此游戏」支持中文、英文互译，可选中一段翻译、恢复原文、复制与取消。结果按段缓存到本地，失败时保留尚未翻译的原文，下次重试优先使用已完成的缓存。
- 报错：集中显示模组声明的缺失依赖、文件缺失、顺序问题、冲突、版本声明和扫描异常；读取旧版 `Player.log` 与 1.7 的 `Logs/Player.log`，查看原始内容与错误上下文，按严重程度和文字过滤，定位模组或导出诊断到本地。
- 存档：读取 `.rws` 的版本和模组清单，展示缺失、未启用、多出及相对顺序差异。可载入存档的模组顺序、在内置工坊查找选中模组、手动备份或定位存档。匹配只读存档头，不等于整份存档的完整性检查，也不会自动进入该存档。
- 备份恢复：显示当前数据目录的旧版配置备份、手动配置快照、用户标记可用的配置、存档备份与恢复前副本。恢复前展示路径和配置差异，先保存当前文件，再原子替换；游戏运行时拒绝恢复。
- 设置：游戏目录、用户数据目录、可选工坊目录、附加启动参数、启动后最小化，以及启动器背景、背景明暗和游戏主菜单背景。
- 保护：Core 不可停用；游戏运行时不允许应用模组或重复启动；读取不修改游戏；每次覆盖加载列表前备份；保留未知 Package ID 与配置中的其他 XML 内容；检测配置文件变化。

手动应用前会提示未启用的声明依赖及未找到文件的模组。启动时遇到缺失文件、缺失依赖、缺少 Core 或作者声明的冲突会跳转报错页；版本与顺序警告不会阻止启动。自动排序依据作者声明，无法推断所有运行时冲突。版本声明不匹配也需要进一步核实。尚未实现版本自动切换、游戏更新、Steam 客户端账号自动登录及自动读取存档进入游戏。

首次进入工坊需要网络和 Microsoft Edge WebView2 Runtime。之后切换功能页不会重新导航；完全退出再打开仍需加载 Steam 页面。连接失败会显示重试页，并记录到「报错」。

## 接入玩家自己的 AI（MCP）

本版提供本地 **stdio MCP 服务** `RimLaunch.Mcp.exe`。模型和账号由玩家的 AI 客户端提供，启动器不需要 API Key。客户端需要支持启动本地 MCP 子进程；仅能添加远程 HTTP 地址的客户端无法直接连接本版。

1. 打开启动器顶部「AI」，或模组页「AI 排序」。勾选「启用 MCP，并共享当前模组列表」。
2. 展开「连接配置与使用步骤」，点击「复制 MCP 配置」，添加到 AI 客户端并重新连接。配置使用程序当前位置，移动启动器后需要重新复制。请将 `RimLaunch.exe` 与 `RimLaunch.Mcp.exe` 放在同一个目录。
3. 点击「复制使用提示词」并发给 AI，让它先读取状态、分页读取模组、校验完整顺序，再提交建议。连接期间保持启动器运行。
4. 返回启动器预览建议和位置变化，点击「采用到待应用列表」，再回模组页「应用更改」。采用后可撤销本次排序；如果又手动改过顺序，撤销会被阻止，以免覆盖新操作。

常见客户端使用以下配置结构（不同客户端的外层字段可能不同，以客户端要求为准）：

```json
{
  "mcpServers": {
    "rimlaunch": {
      "command": "C:\\RimLaunch\\RimLaunch.Mcp.exe",
      "args": ["--storage", "C:\\RimLaunch\\launcher-data"]
    }
  }
}
```

接口提供以下十二个工具。

| 工具 | 功能 |
| --- | --- |
| `rimlaunch_get_state` | 当前配置名、游戏版本、共享时间、列表版本与已启用顺序 |
| `rimlaunch_list_mods` | 分页读取名称、ID、版本、依赖、前后加载约束和声明冲突；默认只列启用模组 |
| `rimlaunch_validate_order` | 检查完整排序，返回错误、警告与移动数量 |
| `rimlaunch_propose_order` | 提交标题、理由及完整排序，等待玩家在启动器采用 |
| `rimlaunch_get_dependencies` | 核对前置和反向依赖 |
| `rimlaunch_get_logs` | 在授权期内读取预览过的日志摘录 |
| `rimlaunch_scan_conflicts` | 在授权期内读取已检查的声明冲突和文件风险 |
| `rimlaunch_get_save_mods` | 在授权期内读取选中存档的模组 ID |
| `rimlaunch_get_workshop_info` | 在授权期内读取本地工坊编号及链接 |
| `rimlaunch_compare_presets` | 在授权期内比较选中方案与当前列表 |
| `rimlaunch_propose_mod_changes` | 提议变更启用集合，单独显示增减项供玩家确认 |
| `rimlaunch_create_preset` | 提交独立方案，玩家确认后另存为新的游戏 .rml 文件 |

排序工具 `rimlaunch_propose_order` 保持启用集合不变。启停变更与另存方案各走单独的预览和确认流程。MCP 工具无法直接改写游戏配置、启动游戏或替玩家订阅模组。未知或重复 ID、缺少 Core、列表版本过期，以及缺失文件、依赖、声明冲突或违反加载约束的排序无法采用。版本声明警告仍会展示；没有元数据支持的兼容关系无法仅凭排序校验保证。

共享内容包括模组名称、ID、来源、版本声明、依赖、冲突、当前配置名和待应用顺序，也可让 AI 查询未启用模组的元数据。额外共享需要在「AI」页逐项预览并授权，每项有效期 15 分钟。切换启动配置、修改待应用列表、刷新资料、撤回授权或正常关闭启动器都会清除额外共享。日志会尝试隐藏路径、账号与敏感字段，仍请逐行核对。撤回无法收回客户端已读取的信息。启动器不会共享整个存档或浏览器 Cookie。AI 客户端可能把共享信息发送给其使用的模型服务。关闭共享会清空共享列表，并拒绝已有连接的新工具调用。

共享状态保存在 `launcher-data/mcp/state.json`，待处理建议在 `mcp/proposals`，已采用/忽略记录在 `mcp/history`。列表、元数据或配置发生变化后，旧建议会失效。正常关闭启动器时清空共享列表；异常退出时可能留下最后一次快照和预览摘录，需重新打开启动器同步。过期摘录无法继续通过工具读取。支持协议版本协商（2025-11-25、2025-06-18、2025-03-26、2024-11-05）。没有开放网络端口或远程 HTTP 服务。

## 介绍阅读与翻译

在「模组」页单击一个模组，底部先显示其 `About/About.xml` 中的完整文字介绍。工坊模组会自动加载对应官方详情网页，随后右侧更新为网页上的公开介绍。点击「译成中文」或「English」翻译；先选中文字则只翻译选中部分。「原文」恢复完整原始介绍。将鼠标停在模组信息上可查看作者、版本、依赖与声明顺序。右侧整页滚动条用于上下查看模组列表和详情；网页和介绍自身也可以独立滚动，分隔条可调整阅读空间。

底部保留在模组页内，不再需要点击「工坊详情」跳转。未识别到工坊编号的本地模组继续显示本地介绍；网络失败会提供提示和「重新读取」。搜索仍位于顶部的「工坊」页，不会把选中模组自动改为搜索结果。

在「工坊」页打开一个模组详情，或点击「环世界商店」，页面加载后右侧自动显示当前页面的公开介绍。可上下滚动阅读全文，也可拖动中间分隔条调整左右宽度。选择中文或 English 即可翻译，收起面板可恢复浏览器宽度。切换详情页时会重新读取当前介绍；读取失败可点击「读取当前介绍 / 翻译」重试。Steam 中文/English 按钮切换网页语言；作者没有提供译文的介绍，需要使用右侧翻译按钮。

在线翻译使用 MyMemory 免费接口，不需要配置 API Key。**点击翻译会把对应介绍文字发送至 MyMemory**；浏览或读取介绍不会自动翻译，不会将 Steam 登录状态、账号资料、游戏配置或存档发送给翻译服务。翻译可用性受网络、共享 IP 和服务额度影响；达到额度或超时会明确显示原因。已缓存的译文可以离线复用。长介绍建议先选中需要了解的段落翻译。

当前自动识别只面向中文和英文，也可用下拉框指定原文语言。阅读器展示文字、列表和链接文字，不展示原始网页图片或执行介绍中的脚本。翻译作用于介绍文字，不会修改模组文件，也不是游戏内汉化；机器翻译可能有误，原文始终保留。商店阅读支持 `/app/` 商品页的「关于此游戏」，工坊阅读支持模组详情页，不读取聊天、评论、账号或结算内容。

## 自定义背景

在「设置 → 背景与外观」分别选择启动器背景和游戏主菜单背景。支持 PNG、JPG、BMP 静态图片，单张最多 32 MB、边长最多 8192、总像素最多 4000 万；导入时最长边缩至最多 3840 并保存为 PNG。图片会复制到启动器缓存，之后移动或删除原图不会影响使用。

启动器背景选择后立即生效，可调整遮罩明暗并点击「保存明暗」，也可恢复默认主题。游戏背景需要选择图片后点击「应用游戏背景」：启动器在游戏 `Mods/RimLaunch_CustomBackground` 中生成个人背景模组，将它排在当前待应用列表末尾，再点击「应用更改」或启动游戏才会写入加载列表。运行中的游戏需要先退出，重新启动后生效。

背景模组只替换 `ExpansionDef/backgroundPath`，不修改游戏原始文件或存档。它控制主菜单背景，不改变殖民地地图画面；同一个游戏安装下的各启动配置共用这张图片，可以分别启用或停用该模组。存在其他背景模组时请保持此模组排在它们后面。「恢复默认」将其从待应用列表移除；应用更改并重启游戏后恢复，文件仍保留。更新图片时旧模组保存在游戏目录的 `.rimlaunch-background-history`，不被当作重复模组扫描。

背景功能已通过隔离安装、图片导入、持久化、补丁生成及恢复测试，并核对本机游戏的背景定义；尚未启动真实游戏检查最终主菜单效果。

## 数据与备份

启动配置：`RimLaunch.exe` 同目录的 `launcher-data/launch-profiles.json`。初次运行从旧版 `settings.json` 和当前游戏模组列表读取为「默认配置」，保存配置、切换配置、应用或启动时持久化；不会自动改写原版游戏配置。

独立配置的数据目录：`launcher-data/instances/<配置 ID>`。新建时复制原 `ModsConfig.xml` 并设置所选模组顺序，保留其他 XML 字段；不复制存档、游戏本体或其他偏好。它仍使用同一游戏与模组安装，不能隔离工坊文件更新。共享目录配置则共用同一组存档和设置，在应用或启动时切换模组顺序。新建与切换配置不会自动移动原存档。

左侧切换配置只加载待应用顺序；刷新资料重新读取磁盘中的列表。启动器检测外部配置变化后要求刷新，不会直接覆盖其他管理器刚保存的列表。

新模组方案：游戏用户数据目录的 `ModLists/*.rml`，与游戏共用。原有 `ModLists/*.xml` 方案也会列出。旧版启动器的 `launcher-data/profiles/*.json` 仍可读取，载入后可另存为 `.rml`。覆盖已有 `.rml` 前会生成同目录备份。

工坊缓存与登录状态：`launcher-data/webview2`。启动器错误日志：`launcher-data/launcher.log`。更新时保留整个 `launcher-data`；搬到其他位置后，需要在启动配置中重新检查绝对数据路径。不要把浏览器登录缓存发送给别人。

介绍译文缓存：`launcher-data/translations`，按原文和翻译方向保存。介绍更新后使用新的缓存，不会覆盖原文或模组文件。

背景偏好：`launcher-data/appearance.json`；导入图片：`launcher-data/backgrounds`。游戏图片按游戏安装路径记录，更新启动器时保留这两个位置。

默认游戏数据位置：`%USERPROFILE%\AppData\LocalLow\Ludeon Studios\RimWorld by Ludeon Studios`。

模组列表：用户数据目录中的 `Config/ModsConfig.xml`。每次应用前的旧配置仍保存在同一目录，文件名为 `ModsConfig.xml.backup-日期时间-随机后缀`，现在可以直接从「备份」页预览与恢复。

新快照与存档备份：`launcher-data/backups/<数据目录的摘要>`，每份包括 JSON 记录和 XML / RWS 副本。不同数据目录分别列出。恢复会校验备份内容、路径和目标是否在恢复期间被其他程序修改；当前文件先留作「恢复前配置 / 恢复前存档」。损坏的备份记录会出现在报错页。

自动存档备份默认开启，每个存档保留 3 份，可在配置设置中调整或关闭。首次启动需复制当前目录的全部 `.rws`，后续用文件大小与修改时间判断是否变化；只清理超过保留数量的「启动前存档」，不会清理手动、恢复前或用户标记可用的备份。备份失败会中止此次启动并显示原因。

启动器会把用户数据目录作为完整引号包裹的 `-savedatafolder=...` 参数传给游戏，保证管理的列表与启动时使用的配置一致。附加参数中不应再次设置此参数。

## 开发与验证

在 Windows x64 上安装 .NET 10 SDK，并从项目根目录运行以下命令。内置浏览器使用 Microsoft.Web.WebView2 NuGet 包。

```powershell
dotnet build App/RimworldLauncher.csproj -c Release --configfile NuGet.Config
dotnet run --project Core/tests/Core.Tests.csproj -c Release
dotnet run --project Ui.Tests/Ui.Tests.csproj -c Release
dotnet run --project Appearance.Tests/Appearance.Tests.csproj -c Release
dotnet run --project Mcp.Tests/Mcp.Tests.csproj -c Release
dotnet run --project SaveMatching.Tests/SaveMatching.Tests.csproj -c Release
dotnet run --project Core/tests/launch-profiles/LaunchProfiles.Tests.csproj -c Release
dotnet run --project Core/tests/backups/Backups.Tests.csproj -c Release
dotnet run --project Translation.Tests/Translation.Tests.csproj -c Release
# 可选：联网验证中英双向翻译，仅发送两句公开测试文字
dotnet run --project Translation.Tests/Translation.Tests.csproj -c Release -- --live
# 真实 WebView2 集成测试：屏幕外宿主、临时配置、受控网页响应
dotnet run --project Ui.Tests/Ui.Tests.csproj -c Release -- --browser
# 额外访问一个公开 Steam 工坊详情，验证真实正文读取
dotnet run --project Ui.Tests/Ui.Tests.csproj -c Release -- --browser --live-browser
```

测试覆盖 XML 备份、外部配置变更、异常 XML、Core 保护、原生方案、日志与依赖、Steam 库检测、启动参数、存档头与差异、配置迁移/隔离、备份保留与恢复竞态，以及翻译分段、缓存、额度、取消、返回格式和 Steam 页面范围校验。界面测试使用独立模拟安装与配置，验证双栏、方案、配置切换、存档匹配、备份恢复、启动准备、背景设置、翻译交互和四种界面语言的切换与持久化，并输出正常尺寸与最小窗口的页面渲染图。测试宿主还会启动独立的模拟进程，检查试跑配置隔离、日志采样和运行报告。

浏览器测试在不激活、屏幕外的独立宿主中运行真实 WebView2，验证 Windows SDK 依赖、页面正文读取、独立滚动、介绍翻译、切换语言时保留译文和滚动位置、缓存页面复用、迟到请求、超时恢复和弹窗拦截。测试不向桌面注入点击或键盘输入、不启动真实游戏、不修改真实配置或存档；真实数据另做只读检查。

使用 PowerShell 构建两个程序，或生成免安装发布目录。项目依赖会从 NuGet 恢复。

```powershell
./scripts/build.ps1
./scripts/build.ps1 -Publish
```

发布目录为 `artifacts/win-x64`。测试使用临时游戏目录。带有 `--live` 或 `--live-browser` 的命令会联网。使用 `--render-real` 会读取本机游戏目录，生成的图片可能包含路径或存档名，请勿直接上传。

## 参与开发

- `App` 包含 WPF 窗口、内置网页和语言资源。简体中文是界面的原始文本。英文和俄语词表位于 `App/en.tsv`、`App/ru.tsv`，每行用制表符分隔键和译文。请保持键一致，换行使用 `\n`，并检查最小窗口 1160 × 760。
- `Core` 负责发现游戏、读取配置、排序、诊断、备份和共享预览。`Mcp` 提供本地 stdio 协议。
- 报告问题时请附启动器版本、游戏版本和复现步骤。先删去日志中的用户名、路径、令牌和存档名。请勿上传整个 `launcher-data`、存档、浏览器数据或模组文件。
- 仓库截图使用独立测试数据。默认插图为本项目生成的原创科幻场景，图标可用 `scripts/generate_icon.py` 生成。

## 许可

RimLaunch 原创代码和随仓库提供的项目素材按 [MIT 许可证](LICENSE) 发布。外部组件保留各自许可。见 [第三方说明](THIRD-PARTY.md)。本项目不包含 RimWorld 本体、Steam 账号数据或创意工坊模组。

## 参考

- 布局灵感：[PCL 官方项目](https://github.com/Meloong-Git/PCL)。未复制其源码或素材。
- 游戏路径及启动约定核对：[RimSort game layout service](https://github.com/RimSort/RimSort/blob/main/app/services/game_layout_service.py)、[savedatafolder 支持讨论](https://github.com/RimSort/RimSort/issues/7)。
- [环世界官网](https://rimworldgame.com/)。本项目与 Ludeon Studios、PCL 无隶属关系，不包含游戏本体。
- [Microsoft WebView2 文档](https://learn.microsoft.com/microsoft-edge/webview2/)。工坊内容由 Steam 提供。
- MyMemory：[接口说明](https://mymemory.translated.net/doc/spec.php)、[免费额度](https://mymemory.translated.net/doc/usagelimits.php)。
- MCP：[stdio 传输](https://modelcontextprotocol.io/specification/2025-11-25/basic/transports)、[生命周期](https://modelcontextprotocol.io/specification/2025-11-25/basic/lifecycle)、[工具协议](https://modelcontextprotocol.io/specification/2025-11-25/server/tools)。
