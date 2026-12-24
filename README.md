# FaceRec

基于 **InsightFace（SCRFD 检测 + ArcFace R50 特征）+ MiniFASNet-V2 静默活体** 的 Windows 人脸 1:N 注册与识别方案（.NET 8 / x64）。

定位：个人非商用、万人规模底库。检测、特征提取、活体判定、检索可在本机完成，不联网、不上传；同一套引擎同时服务桌面端与 Web / 小程序后台。

| 项目 | 类型 | 说明 |
|---|---|---|
| `FaceRec.Win` | WPF 桌面端 | 注册 / 识别 / 底库管理 / 命令行自测 |
| `FaceRec.Core` | 类库 | 检测、特征、活体、对齐、扁平索引、底库等引擎代码 |
| `FaceRec.Server` | WPF 服务端窗体 | 内嵌 Kestrel HTTP API + 静态 Web 页面，带状态栏 / 日志表格 / 托盘 / 设置窗口 / 底库管理窗口（供浏览器 / 微信小程序调用） |

## 功能

### FaceRec.Win（桌面端）
- **人脸注册与识别**（「人脸注册与识别」页）
  - 图像来源：`打开图片`（jpg / jpeg / bmp / png）或 `打开摄像头`（1280×720 预览）→ `拍照并识别`
  - 摄像头列表：下拉框列出本机全部视频采集设备（DirectShow 枚举，含外接 USB 摄像头 / 采集卡），用户选择后打开预览；支持`刷新摄像头列表`，选择结果记到 `%LocalAppData%\FaceRec\camera.txt`，预览中切换设备会直接改开新选的摄像头
  - `检测人脸`：SCRFD-10G 输出人脸框 + 5 点关键点（眼、鼻、嘴角），右侧列表可点选当前人脸
  - `识别选中/全部人脸`：ArcFace R50 提取 512 维归一化特征，与底库做余弦相似度 1:N 检索，给出判定结果与 Top5 候选
  - `注册选中人脸`：填姓名、选分类（下拉框 `分类` 默认「未分类」，自动列出底库已有分类，也可直接输入新分类如 `访客`）后入库；同分类同名自动追加样脸，分类不同视为不同人员；与底库其他人相似度 ≥ 0.55 时弹窗二次确认，防重复注册
  - 滑动条调整 **1:N 判定阈值**（默认 0.50）；勾选 **GPU 推理（DirectML）** 可切换 CPU / GPU
  - **静默活体检测**（默认开启）：不做动作交互，单帧判断真实人脸 / 打印照片 / 屏幕翻拍；真实人脸概率高于阈值（默认 0.60，可调 0.30–0.95）才放行，否则拒绝识别与注册（fail-closed）
  - 活体模型 `minifasnet_v2.onnx` 缺失时不影响检测与识别，界面会提示未启用活体
- **底库管理**（「底库管理」页）
  - 查看人员列表（缩略图、类型、姓名、编号、样脸数、来源）；顶部可按人员类型筛选（全部类型 / 工人 / 学生 / 职工…），并支持按姓名实时搜索（部分匹配、不区分大小写，可与类型筛选叠加）
  - 删除选中人员 / 清空底库 / 更换底库目录 / 重新加载
  - 内置 1:N 检索压测：1,000 / 10,000 / 50,000 人随机特征建索引并跑 100 次 Top5
- **命令行自测**：`--selftest` 一键跑 20 项断言（模型校验、检测、特征、识别、静默活体、底库读写、检索压测、摄像头抓帧）；`--liveprobe` 可打印每张脸的三类活体概率
- **批量导入**：`--import-faces <根目录>` 把根目录下每个一级子文件夹作为一种人员类型（文件夹名即类型，如 `工人` / `学生` / `职工`），按图片文件名（去扩展名）自动注册，默认写入 exe 目录 `Gallery`

### FaceRec.Server（WPF 服务端窗体 / Web 后台 / 小程序 API）
- 复用 `FaceRec.Core` 同一套引擎，提供 `/api/health`、`/api/recognize`、`/api/register`、`/api/gallery` 等 JSON 接口
- **WPF 窗体界面**（参考 `Meals.Server`，`Paway.WPF` `WindowEXT`）：顶部状态灯（HTTP 端口 + 请求数、HTTPS 端口、设备 / 活体、底库人数 / 特征数）、对外地址显示与「复制地址 / 打开 Web」按钮、底库目录说明；中间日志表格（`DataGridEXT`，按级别着色，右键清空）；底部状态条；右上功能栏「设置 / 打开Web / 关于」；关闭窗口收进托盘，托盘双击显示 / 右键退出
- **「设置」窗口**：监听地址、HTTP 端口、HTTPS 端口（0 = 不启用）、CPU、识别阈值、活体阈值、底库目录、模型目录、对外地址；保存写入程序目录 `settings.ini` 并重启生效；命令行参数优先于 `settings.ini`（`SettingsStore.Merge`）
- 自带 Web 页面（`wwwroot\{index.html,app.js,style.css}` 编译为嵌入资源，随 exe 分发，无外部目录；浏览器拍照 / 选图 → 上传识别 / 用当前图片注册），顶部状态栏显示服务、设备、活体与底库统计；**Web 端不提供底库管理界面，底库的查看 / 搜索 / 筛选 / 删除在后台界面完成**：`FaceRec.Server` 主窗口右上角功能栏或地址栏的「底库管理」按钮打开后台底库管理窗口（缩略图列表、姓名搜索、类型筛选、删除选中、清空底库、刷新，数据与 HTTP 接口共用同一份底库并自动刷新），也可在 Win 桌面端「底库管理」页管理；服务端不含小程序代码，微信小程序页面在 Meals 工程 `WeChat\pages\my\face` 中调用本服务接口
- 浏览器 / 小程序拍照后上传，后台返回人脸框、活体分、Top5 候选与识别结论；注册、追加样脸、疑似重复确认、删除人员全部走后台
- **注册的人脸数据本地保存**：默认 `程序目录\Gallery\gallery.bin` + `thumbs\<id>.jpg`，每次增删整库重写（`.tmp` 后替换）；服务重启自动加载（`--gallery` 可改目录）
- 日志：界面内存列表（最多 5000 条）+ 磁盘 `程序目录\logs\server-yyyyMMdd.log`；`/api/recognize` 识别到人员时写入「识别记录：[类型] 姓名（编号，相似度，活体分）」，同一人员 30 秒内去重（避免小程序实时检测每帧刷屏），Web / 小程序共用该记录
- 图标：`FaceRec.Win` 与 `FaceRec.Server` 共用 `logo.ico`（16/24/32/48/64/128/256 多尺寸，窗口 / exe / 托盘）

## 环境要求

- Windows 10 / 11 x64
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)（仅构建需要；运行可用 .NET 8 Desktop Runtime）
- 摄像头可选（无摄像头可用「打开图片」或 Web「选择图片」走完整流程）
- GPU 可选：支持 DirectML 的显卡可提速；驱动不支持时会自动回退 CPU 并提示原因
- 原生依赖若启动报缺 DLL，安装 [Visual C++ 2015–2022 x64 运行库](https://aka.ms/vs/17/release/vc_redist.x64.exe)

NuGet 依赖：

| 包 | 版本 | 所在项目 | 用途 |
|---|---|---|---|
| `Microsoft.ML.OnnxRuntime.DirectML` | 1.19.2 | `FaceRec.Core` | ONNX 推理（CPU / DirectML GPU） |
| `OpenCvSharp4.Extensions` + `OpenCvSharp4.runtime.win` | 4.13.0.20261107 | `FaceRec.Core` | 摄像头采集与图像处理 |
| `Paway.Model` | 1.6.7 | `FaceRec.Win` | 窗口 / MVVM 基座（含 `Paway.WPF`、`CommunityToolkit.Mvvm`） |
| `Microsoft.AspNetCore.App` | .NET 8 共享框架 | `FaceRec.Server` | Kestrel HTTP / HTTPS（SDK Web 自带） |

## 模型文件

模型权重不入库（`.gitignore` 忽略 `Models/`、`*.onnx`），仓库内统一放在 `FaceRec.Win\Models\`；`FaceRec.Server` 构建时会把该目录的 `*.onnx` 拷到自己的输出 `bin\Debug\FaceRec.Server\Models\`。桌面端本身不拷贝模型，运行时从 `exe目录\Models\` 或向上逐级查找 `Models`（含仓库里的 `FaceRec.Win\Models`），两种放法都可用；当前 `bin\Debug\FaceRec.Win\Models\` 也已放一份，便于整目录拷走：

```
FaceRec.Win\Models\（或 bin\Debug\FaceRec.Win\Models\，即 exe 同级的 Models\）
  ├─ det_10g.onnx        # SCRFD-10G 人脸检测，约 16.1 MB
  ├─ w600k_r50.onnx      # ArcFace R50 特征提取，约 166.3 MB
  └─ minifasnet_v2.onnx  # MiniFASNet-V2 静默活体，约 1.7 MB（可选，缺则退化为无活体）
```

`ModelPaths.ResolveModelsDir()` 的查找顺序：`exe目录\Models` → 从 exe 目录向上逐级查找 `Models` / `FaceRec.Win\Models` → 当前工作目录及其上级。模型必须放在名为 `Models` 的文件夹里（直接散放在 `exe` 根目录认不到）；缺失或文件残缺（下载中断）会给出中文提示。

### 下载

来源为 InsightFace 官方 **buffalo_l** 模型包：

```bash
# 方式一：官方发布包（zip，含 5 个 onnx，解出后取 det_10g.onnx 与 w600k_r50.onnx）
curl -L -o buffalo_l.zip https://github.com/deepinsight/insightface/releases/download/v0.7/buffalo_l.zip

# 方式二：国内 hf-mirror 直接下载
curl -L -o Models/det_10g.onnx   https://hf-mirror.com/public-data/insightface/resolve/main/models/buffalo_l/det_10g.onnx
curl -L -o Models/w600k_r50.onnx https://hf-mirror.com/public-data/insightface/resolve/main/models/buffalo_l/w600k_r50.onnx
```

SHA-256 校验：

```
det_10g.onnx        5838f7fe053675b1c7a08b633df49e7af5495cee0493c7dcf6697200b85b5b91
w600k_r50.onnx      4c06341c33c2ca1f86781dab0e829f88ad5b64be9fba56e56bc9ebdefc619e43
minifasnet_v2.onnx  d7b3cd9ba8a7ceb13baa8c4720902e27ca3112eff52f926c08804af6b6eecc7b
```

> 许可：buffalo_l 权重为 InsightFace 开源模型（非商用研究许可），代码为 MIT；`minifasnet_v2.onnx` 来自 MiniFASNet-V2（Apache-2.0，随模型附 LICENSE 与 README）。个人非商用可直接使用，商用需另行获得授权。

## 构建与运行

```bash
# 编译整个解决方案（x64 Debug），产物统一输出到解决方案根目录的 bin\Debug\<项目名>\
dotnet build FaceRec.sln -c Debug

# 桌面端（bin\Debug\FaceRec.Win\ 下，含 exe 与 Models）
bin/Debug/FaceRec.Win/FaceRec.Win.exe

# 服务端（bin\Debug\FaceRec.Server\，含 wwwroot / Models；Web 页面 http://localhost:8089/，HTTPS https://localhost:5443/）
bin/Debug/FaceRec.Server/FaceRec.Server.exe --port 8089 --https
bin/Debug/FaceRec.Server/FaceRec.Server.exe --port 8089 --cpu --gallery D:\data\face_gallery
```

输出目录由根目录 `Directory.Build.props` 统一配置（`OutputPath = bin\$(Configuration)\$(MSBuildProjectName)\`），项目目录下不再生成各自的 `bin`：

| 输出目录 | 内容 |
|---|---|
| `bin\Debug\FaceRec.Win\` | `FaceRec.Win.exe`（WPF 桌面端，含 `Models\`） |
| `bin\Debug\FaceRec.Core\` | `FaceRec.Core.dll`（引擎类库） |
| `bin\Debug\FaceRec.Server\` | `FaceRec.Server.exe`（含 `wwwroot\`、`Models\`） |

> 三个项目按项目名再分一层子目录，而不是混在同一个 `bin\Debug` 里：`FaceRec.Win`（Paway.Model）与 `FaceRec.Server`（Web SDK）会带同名但版本不同的依赖（如 `System.Drawing.Common.dll`、`System.Private.Windows.*.dll`），共用目录会互相覆盖。

- 三个项目均设 `<Optimize>true</Optimize>`（Debug 也开 JIT 优化），保证 SIMD 检索速度，不要关闭
- `FaceRec.Win` 引用 `FaceRec.Core`（`Paway.Model` 仅在 Win 中声明），`FaceRec.Server` 也引用 `FaceRec.Core`；引擎改动只需改 `FaceRec.Core`，两端生效

### 服务端启动参数

```bat
:: 启动（默认尝试 DirectML GPU，失败自动回退 CPU）
cd bin\Debug\FaceRec.Server
FaceRec.Server.exe --port 8089 --https

:: 纯 CPU；自定义底库/阈值
FaceRec.Server.exe --port 8089 --cpu --gallery D:\data\face_gallery
FaceRec.Server.exe --port 8089 --threshold 0.50 --live-threshold 0.60
```

启动后弹出服务端 WPF 窗体，并在日志中打印本机 / 局域网 URL、引擎设备、底库人数和预热耗时；**Web 页面就是 `http://localhost:8089/`**（HTTPS 为 `https://localhost:5443/`）。关闭窗口仅收进托盘，右键托盘「退出」才真正停止服务；勾选设置窗口保存后参数写入程序目录 `settings.ini`，重启生效。

| 参数 | 说明 | 默认 |
|---|---|---|
| `--bind <addr>` | 监听地址：`0.0.0.0` 全部网卡，或 `127.0.0.1` 仅本机（配 nginx 反代） | 0.0.0.0 |
| `--port <n>` | HTTP 端口 | 8089 |
| `--https` / `--https-port <n>` | 同时启用 HTTPS；`--https-port 0` 关闭 | 关闭 / 5443 |
| `--cert <pfx>` `--cert-pass <pwd>` | 自定义证书；不传则首次自动生成自签证书到 `certs\face-local.pfx`（密码 facetest，SAN 含 localhost 与本机局域网 IP） | |
| `--cpu` | 强制 CPU（默认 GPU 优先，失败自动回退 CPU） | |
| `--models <dir>` | 模型目录 | 输出目录 `Models` |
| `--gallery <dir>` | 底库目录（`gallery.bin` + `thumbs\`） | 输出目录 `Gallery` |
| `--threshold <0~1>` | 1:N 识别阈值 | 0.50 |
| `--live-threshold <0~1>` | 活体放行阈值 | 0.60 |
| `--public-url <url>` | 对外访问地址（界面显示与一键复制，如 `https://st.pcylsoft.com:9020/`） | 空 |

`settings.ini` 位于 exe 同目录，键名与命令行开关一致，例如：

```ini
--bind=127.0.0.1
--port=8089
--https-port=0
--cpu
--gallery=E:\Server\FaceRec.Server\Gallery
--public-url=https://st.pcylsoft.com:9020/
```

启动时先读 `settings.ini`，再合并命令行参数（命令行优先）。删除该文件即恢复默认值。

> **摄像头与 HTTPS**：浏览器 `getUserMedia` 只在 `localhost` 或 HTTPS 页面可用。局域网手机访问请加 `--https`（自签证书需在手机/电脑上信任，或仅做「选择图片」上传）；不用摄像头时纯 HTTP 也可以。

### 发布（FaceRec.Win / FaceRec.Server，框架依赖，同 Meals.Server）

两个可执行项目的 csproj 都内置了发布配置（`SelfContained=false` + `RuntimeIdentifier=win-x64`、原生库平铺、剔除 pdb、发布前清空输出目录）：

```bash
dotnet publish FaceRec.Win/FaceRec.Win.csproj -c Release -o <目录>
dotnet publish FaceRec.Server/FaceRec.Server.csproj -c Release -o <目录>
```

- 目标机器需 .NET 8 运行时（x64）：`FaceRec.Win` 需要 **.NET 8 Desktop Runtime**（`Microsoft.NETCore.App` + `Microsoft.WindowsDesktop.App`）；`FaceRec.Server` 还需要 **ASP.NET Core Runtime 8**（`Microsoft.AspNetCore.App`）
- 模型权重不在源码目录，发布后需手动复制 3 个 onnx（`det_10g.onnx` / `w600k_r50.onnx` / `minifasnet_v2.onnx`）到发布目录 `Models\`
- 目标机器缺少 `msvcp140.dll` / `msvcp140_1.dll` / `vcruntime140*.dll` 时，把对应 VC 运行库 DLL 放到程序目录（或安装 VC++ 2015-2022 x64 运行库）

### 发布与远程部署（49.233.20.181 / st.pcylsoft.com:9020）

服务器上已按如下方式部署（与现有 `Meals.Server` / `ScreenShare.Server` 共存，不改动原站点）：

| 项 | 值 |
|---|---|
| 部署目录 | `E:\Server\FaceRec.Server\`（`app\` 程序、`Gallery\` 底库数据、`backup\` 配置备份） |
| 启动方式 | 框架依赖发布（csproj 已按 `Meals.Server` 配置 `SelfContained=false` + `win-x64` + 剔除 pdb/语言目录）：`dotnet publish FaceRec.Server/FaceRec.Server.csproj -c Release -o <目录>`；服务器需 **.NET 8 Desktop Runtime + ASP.NET Core Runtime 8（x64）**（`Microsoft.NETCore.App` / `Microsoft.WindowsDesktop.App` / `Microsoft.AspNetCore.App` 三套共享框架）；开机自动登录（`AutoAdminLogon=1`）后在公共启动目录放快捷方式 `C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Startup\FaceRec.Server.lnk`，与 Meals / nginx 相同 |
| 运行参数 | `settings.ini`：`--bind=127.0.0.1 --port=5080 --https-port=0 --cpu --gallery=E:\Server\FaceRec.Server\Gallery --public-url=https://st.pcylsoft.com:9020/` |
| 反向代理 | `E:\Server\nginx-1.30.1\conf\servers\facerec-9020.conf`：`listen 9020 ssl`，证书复用 `etc/st.pcylsoft.com_bundle.pem` + `.key`，`proxy_pass http://127.0.0.1:5080`，`client_max_body_size 32M` |
| 443 路径反代 | `nginx.conf` 主站 443 server 内新增 `location ^~ /facerec/` → `http://127.0.0.1:5080/`（去前缀）：`https://st.pcylsoft.com/facerec/api/*` 直接走 443 主域名，小程序合法域名只填 `https://st.pcylsoft.com` 即可，无需额外端口；`location = /facerec/` 302 到 `https://st.pcylsoft.com:9020/`（Web 首页） |
| nginx include | `nginx.conf` 原 `include servers/*;` 改为 `include servers/*.conf;`（Windows nginx 的 `*` 会匹配到 `..` 目录导致 `ReadFile() ... failed (1: Incorrect function)`），备份在 `E:\Server\FaceRec.Server\backup\nginx.conf.before-facerec.bak` |
| 对外地址 | `https://st.pcylsoft.com:9020/`（证书匹配域名，TLS 校验通过）；`https://49.233.20.181:9020/` 也可访问（IP 与证书 CN 不符，浏览器会提示） |
| 防火墙 | 服务器已有入站规则 `9001-9020 Allow`，9020 无需新增规则 |
| Web / 小程序 | Web 首页 `https://st.pcylsoft.com:9020/`（`/facerec/` 会 302 到 9020；`/app.js` `/style.css` 由嵌入资源提供）；小程序服务器地址填 `https://st.pcylsoft.com/facerec`（Meals `pages/my/face/face.js` 默认值，旧版保存的 `:9020` 地址会自动迁移） |

发布注意：`Models`（3 个 onnx 模型）不在源码仓库里，发布后需手动复制到发布目录的 `Models\`；发布包不包含 `settings.ini`（服务器已有配置保留即可）。发布包中已 app-local 附带 `msvcp140.dll / msvcp140_1.dll / vcruntime140.dll / vcruntime140_1.dll` 等 VC 运行库 DLL（服务器 System32 缺少 `msvcp140_1.dll` 时 `Microsoft.ML.OnnxRuntime.NativeMethods` 会初始化失败）；nginx 每次改动先 `nginx -t` 再 `nginx -s reload`，原 80/443/9006/9009/9010 站点不受影响。

### 命令行自测

```bash
# 需要模型目录可解析；图片目录默认 D:\paddle_work\face_test，可传参指定
bin/Debug/FaceRec.Win/FaceRec.Win.exe --selftest [图片目录] [camera] [gpu]

# 诊断：打印目录下每张脸的三类活体概率（真实 / 打印 / 翻拍）
bin/Debug/FaceRec.Win/FaceRec.Win.exe --liveprobe [图片目录] [gpu]

# 批量注册：一级子文件夹名 = 人员类型，图片名（去扩展名）= 姓名
# 可选 --gallery <目录> 指定底库（默认 exe 目录\Gallery）、gpu 启用 DirectML
bin/Debug/FaceRec.Win/FaceRec.Win.exe --import-faces "D://Faces" [--gallery "D://...//Gallery"] [gpu]
```

- 图片目录需包含 `obama.jpg` / `obama2.jpg` / `biden.jpg` / `two_people.jpg`（缺某张会跳过）
- `camera`：额外测摄像头打开并抓 3 帧
- `gpu`：用 DirectML 推理（否则 CPU）
- 结果打印到控制台并写入输出目录 `selftest_result.txt`，退出码 `0` 表示全部通过（共 20 项断言，含静默活体放行 / 活体模型缺失用例）
- `--import-faces`：每张图取面积最大的人脸（不做活体），大特写（脸占满画面）自动缩到 1/2、1/4 加白边重试；同一源文件重复导入会跳过（幂等），同「类型 + 姓名」但来源文件不同的追加为样脸；过程写 `import_faces_progress.log`，结果写 `import_faces_result.txt` 与逐图明细 `import_faces_report.csv`

## 服务端 HTTP 接口

请求统一用 `multipart/form-data`，图片字段名 `file`（或 `image`）；也可以直接把图片字节作为 `image/*` 的请求体。返回统一为 JSON（`camelCase`）。识别类表单字段 `liveness=0` 可关闭本次活体校验（默认开启）。

| 方法 | 路径 | 说明 |
|---|---|---|
| GET | `/api/health` | 服务状态、设备、阈值、底库人数、活体模型状态 |
| POST | `/api/recognize` | 识别（1:N）。表单：`file`、`liveness`（可选） |
| POST | `/api/register` | 注册。表单：`file`、`name`、`liveness`、`force`、`faceIndex`（可选，默认面积最大的人脸） |
| GET | `/api/gallery` | 人员列表（id/姓名/type 类型/样脸数/缩略图地址/来源/时间）。可选查询参数：`q` 姓名模糊搜索、`type` 类型精确筛选（`__none__` 表示未分类）、`page` 与 `pageSize` 分页；不传 `pageSize` 返回全部人员（兼容旧调用方），返回还带 `total/filtered/page/pageCount/types` |
| DELETE | `/api/gallery/{id}` | 删除人员（特征 + 缩略图） |
| GET | `/api/thumb/{id}` | 对齐缩略图 JPEG（112×112） |

### POST /api/recognize 返回示例

```json
{
  "ok": true,
  "summary": "识别结果：是【Obama】（编号 1）\n相似度 0.777 ≥ 阈值 0.50\n活体检测：通过（1.00 ≥ 阈值 0.60）",
  "width": 910, "height": 1137,
  "device": "GPU (DirectML)",
  "threshold": 0.5, "livenessThreshold": 0.6,
  "livenessRequested": true, "livenessActive": true, "livenessAvailable": true,
  "primaryIndex": 0,
  "timings": { "detectMs": 91.1, "livenessMs": 9.1, "extractMs": 49.6, "searchMs": 0.08, "totalMs": 166.0 },
  "gallery": { "persons": 2, "embeddings": 3 },
  "faces": [{
    "index": 0,
    "box": { "x1": 375, "y1": 82, "x2": 608, "y2": 432 },
    "score": 0.889, "landmarks": [{ "x": 499, "y": 278 }],
    "width": 233, "height": 350,
    "liveness": 1.0, "livenessPassed": true, "blockedByLiveness": false,
    "matches": [{ "personId": 1, "name": "Obama", "score": 0.777 }],
    "recognized": true, "personId": 1, "name": "Obama", "matchScore": 0.777
  }]
}
```

- **活体 fail-closed**：`liveness < livenessThreshold` 时 `blockedByLiveness=true`、`recognized=false`、`name=null`、`matches=[]`（不向客户端泄露任何身份与候选），`summary` 以「识别被拒绝」开头。
- 关闭活体（`liveness=0`）时 `livenessActive=false`，人脸的 `liveness` 为 `null`，`livenessMs` 为 0。
- 活体模型缺失时服务仍可检测/识别，`livenessAvailable=false` 并带 `livenessError`，此时不启用活体（与 WPF 端一致）。

### POST /api/register 行为

1. 同名已存在 → 追加样脸，`action: "appended"`。
2. 不同名但与底库某人相似 ≥ 0.55（`duplicateThreshold`）且未带 `force=1` → **HTTP 409**，`{ ok:false, code:"need_confirm", needConfirm:true, duplicate:{ personId, name, score } }`，**不写入**；客户端确认后带 `force=1` 再提交。
3. 活体开启且不通过 → **HTTP 403**，`code: "liveness_failed"`，不写入。
4. 成功 → 200 `{ ok:true, action:"added", person:{ id, name, sampleCount }, gallery:{ persons, embeddings }, liveness, timings }`。

### 错误返回

| HTTP | code | 场景 |
|---|---|---|
| 400 | `name_required` / `no_face` / `bad_image` / `no_image` / `image_too_large` | 表单/图片问题 |
| 403 | `liveness_failed` | 活体未通过，拒绝注册 |
| 409 | `need_confirm` | 疑似重复注册，需 `force=1` |
| 404 | `not_found` | 删除不存在的人员 |
| 500 | `internal_error` | 未预期异常（控制台有堆栈） |

### curl 示例

```bash
curl -F "file=@obama.jpg" http://localhost:8089/api/recognize
curl -F "file=@obama.jpg" -F "name=Obama" http://localhost:8089/api/register
curl -F "file=@obama.jpg" -F "name=Obama2" -F "force=1" http://localhost:8089/api/register
curl -F "file=@obama.jpg" -F "liveness=0" http://localhost:8089/api/recognize
curl http://localhost:8089/api/gallery
curl "http://localhost:8089/api/gallery?q=张&type=学生&page=1&pageSize=48"
curl -X DELETE http://localhost:8089/api/gallery/1
```

## Web 前端（源文件 `FaceRec.Server\wwwroot\`，编译为嵌入资源随 exe 分发）

打开 `http://localhost:8089/`（公网部署为 `https://st.pcylsoft.com:9020/`）即可使用，单页无外部依赖：

- 摄像头预览（前置/后置切换）、**拍照并识别**、**拍照并注册**、**选择图片**（无摄像头 / HTTP 局域网时兜底）
- 活体开关（请求级 `liveness=0/1`）；识别阈值与活体阈值在后台统一配置，页面只读展示
- 结果区：原图 + 画框（命中绿 / 未匹配蓝 / 非活体红）+ 关键点；`summary`、每张脸明细、Top5 候选、各阶段耗时
- 注册：填姓名后「用当前图片注册」；疑似重复弹浏览器确认，确认后自动 `force=1`
- 底库卡片：人数/特征数、缩略图、样脸数、删除（带确认）
- 响应式：桌面双栏、手机单栏

## 微信小程序前端

小程序页面不在本仓库：已并入 Meals 小程序工程 `D://Tinn//Meals//WeChat//pages//my//face`（「我的 → 人脸识别」，位于「远程桌面」下方），调用本服务的 `/api/health`、`/api/recognize`、`/api/register`、`/api/gallery`、`/api/thumb/{id}`。

- 模拟器：服务器地址填 `http://127.0.0.1:8089`
- 真机调试：同一局域网填 `https://<电脑IP>:5443`（后台用 `--https` 启动，自签证书需在调试设置中忽略校验，或勾选「不校验合法域名」）
- 正式发布：后台部署在已备案域名的 **HTTPS（有效证书）** 上，并在小程序后台「开发管理 → 开发设置 → 服务器域名」把该域名加入 `uploadFile` / `request` 合法域名；当前服务器已部署 `https://st.pcylsoft.com:9020`，并在 443 主域名提供 `https://st.pcylsoft.com/facerec` 路径反代（小程序服务器地址填这个，走 443 默认端口，避免合法域名额外端口限制）

## 使用流程

1. 启动 `FaceRec.Win.exe`，默认进入「人脸注册与识别」页（首次访问自动加载模型与底库）
2. 注册：`打开图片` 或 `打开摄像头` → `拍照并识别` → `检测人脸` → 在右侧列表选中目标人脸 → 左侧填姓名、选分类（默认「未分类」，可选底库已有分类或直接输入新分类）→ `注册选中人脸`
3. 识别：换一张图 / 重新拍照 → 点 `识别选中/全部人脸`，右侧显示判定结果（是否命中、姓名、相似度与阈值）及 Top5 候选
4. 管理：切到「底库管理」查看 / 删除 / 清空人员、更换底库目录、跑检索压测
5. Web / 小程序：启动 `FaceRec.Server.exe`，浏览器打开 `http://localhost:8089/`（局域网 / 真机见上文 HTTPS 说明）；小程序端使用 Meals 工程中的「人脸识别」页面

### 底库存储

- 默认目录：`exe目录\Gallery\`（`gallery.bin` + `thumbs\<id>.jpg` 缩略图），可在底库页 `更换目录`（服务端用 `--gallery` 指定）
- `gallery.bin` 为二进制存储归一化特征、姓名、人员类型（`Type`，批量导入取文件夹名，空 = 未分类）、编号、时间与缩略图相对路径；文件损坏会报错提示；增删后整库重写（先写 `.tmp` 再替换，进程内锁保护）
- 格式版本：v2 在 Name 后增加 Type 字段，仍可读取 v1（Type 视为空）；**旧版程序无法读取 v2 底库**，把批量导入后的底库拷到服务端时，服务端程序需同步更新为本次版本
- 每条特征为 512 维 float（L2 归一化），1 万人约 20 MB；Web 上传的注册来源固定记为 `Web上传`

## 算法与性能

- 检测：SCRFD-10G，输入 640×640
- 对齐与特征：5 点关键点相似变换裁剪 112×112 → ArcFace w600k_r50 → 512 维 L2 归一化向量
- 检索：`FlatIndex` 扁平 `float[]` + `Vector<float>` SIMD 暴力点积余弦，同一人只保留最高分，Top5
- 活体：检测框中心 2.7 倍最长边裁方形 → 80×80 BGR 原始 0~255 → MiniFASNet-V2 三类 softmax（打印攻击 / 真实人脸 / 屏幕重放），取真实类概率与阈值比较

| 指标 | CPU | GPU（DirectML） |
|---|---|---|
| 检测（SCRFD-10G） | 约 80–140 ms | 约 78–82 ms |
| 特征（ArcFace R50） | 约 112–125 ms | 约 44–50 ms |
| 1 万人检索（Top5） | 平均约 1.7–2.5 ms | 同左（纯 CPU SIMD） |
| 5 万人检索（Top5） | 平均约 8.5 ms，内存 < 100 MB | 同左 |
| 静默活体（80×80） | 约 5–15 ms/张 | 同左（固定 CPU 会话） |

- 阈值默认值：`1:N 判定阈值 0.50`（同人一般 0.6–0.8，异人 < 0.3）；`疑似重复注册 0.55`；`活体阈值 0.60`（真实人脸概率低于该值拒绝识别/注册）。建议上线前用实际业务照片标定
- 活体固定走 CPU 会话（模型小、开销低，避免 DirectML 首帧编译与额外显存）
- 首次切到 GPU（或首次 GPU 推理）有 DirectML 算子编译开销，可能明显变慢，之后进入稳态；驱动不支持时自动回退 CPU
- **推理串行**：ONNX Runtime 的 DirectML 会话不能并发 Run（实测 4 路并发会 `AccessViolationException` 崩进程），服务用 `SemaphoreSlim(1,1)` 把「检测+活体+特征」整段串行；单次 GPU 稳态约 0.15~0.25 s，只适合个人 / 小规模并发。需要更高并发时应部署多个实例或在单实例内做多会话池

## 项目结构

```
FaceRec/
├─ FaceRec.sln
├─ Directory.Build.props            # 统一输出到 bin\$(Configuration)\<项目名>\
├─ bin/Debug/                       # 构建产物（不入库）
│  ├─ FaceRec.Win/
│  ├─ FaceRec.Core/
│  └─ FaceRec.Server/
├─ FaceRec.Win/                     # WPF 桌面端
│  ├─ FaceRec.Win.csproj            # 引用 FaceRec.Core、Paway.Model
│  ├─ App.xaml(.cs)                 # 启动入口，处理 --selftest / --liveprobe / --import-faces
│  ├─ FaceImportCommand.cs          # --import-faces 命令行批量注册
│  ├─ MainWindow.xaml(.cs)          # 主窗口（Paway.WPF WindowEXT）
│  ├─ MainWindowModel.cs            # 标题与两个标签页的分发
│  ├─ SelfTest.cs                   # 20 项命令行自测与 --liveprobe
│  ├─ Pages/
│  │  ├─ FacePage.xaml(.cs)         # 人脸注册与识别
│  │  └─ GalleryPage.xaml(.cs)      # 底库管理与压测
│  └─ Models/                       # 模型权重（不入库）
├─ FaceRec.Core/                    # 引擎类库（Win / Server 共用）
│  ├─ FaceRec.Core.csproj
│  └─ Method/
│     ├─ FaceEngine.cs              # 引擎门面：检测 / 特征 / 活体 / 对齐 / 释放
│     ├─ LivenessDetector.cs        # MiniFASNet-V2 静默活体（ONNX，CPU）
│     ├─ ScrfdDetector.cs           # SCRFD-10G 检测（ONNX）
│     ├─ ArcFaceEmbedder.cs         # ArcFace R50 特征（ONNX）
│     ├─ FaceContext.cs             # 进程级共享引擎与底库、阈值常量
│     ├─ FaceGallery.cs             # 底库读写（gallery.bin + thumbs，含 Type 类型与批量写入）
│     ├─ FaceImporter.cs            # 按文件夹分类型的目录批量注册
│     ├─ FlatIndex.cs               # SIMD 扁平 1:N 检索
│     ├─ FaceImage.cs               # 位图加载 / 24bpp 转换
│     ├─ FaceDraw.cs                # 检测框 / 关键点 / 结果绘制
│     ├─ CameraSession.cs           # OpenCV 摄像头（MSMF → DSHOW，全黑帧探测；关 MSMF 硬件转换）
│     ├─ ModelPaths.cs              # 模型定位与完整性校验
│     └─ FaceTypes.cs               # FaceBox / FaceDetectResult / FaceMatch
└─ FaceRec.Server/                  # WPF 服务端窗体 / Web 后台 / 小程序 API
   ├─ FaceRec.Server.csproj         # WPF + WinForms + AspNetCore FrameworkReference，引用 FaceRec.Core，拷 Models，嵌入 wwwroot 资源
   ├─ App.xaml(.cs)                 # Paway.WPF 主题、PMethod.InitApp、读取 settings.ini + 命令行合并
   ├─ MainWindow.xaml(.cs)          # 服务端窗体：状态灯 / 地址栏 / 日志表格 / 功能栏，托盘
   ├─ MainWindowModel.cs            # 启动 Host、统计刷新、日志、清空 / 设置 / 打开Web / 关于 / 复制地址
   ├─ SettingsWindow.xaml(.cs)      # 设置窗口 → 保存 settings.ini
   ├─ SettingsStore.cs              # settings.ini 读写与 Merge（命令行优先）
   ├─ FaceServerHost.cs             # Kestrel（HTTP/HTTPS、自签证书）、路由中间件、API、嵌入页面读取
   ├─ FaceApiService.cs             # 识别 / 注册 / 底库 API 业务（本地持久化）
   ├─ ViewLocator/ViewModelLocator.cs
   ├─ logo.ico                      # 应用 / 窗体 / 托盘图标（与 Win 共用）
   ├─ Models/                       # 模型源（构建时拷到输出 Models\）
   └─ wwwroot/                      # 浏览器页面源文件（index.html / app.js / style.css，嵌入 exe）
```

## 已知限制

- **活体为单帧静默活体**：按检测框中心 2.7 倍边长裁方形→80×80（BGR 0~255）判断真实/打印/翻拍，不做动作交互；挡打印照片与屏幕翻拍，不挡视频回放 / 3D 面具 / 深伪；未用真实打印照片与屏幕翻拍样本实测阈值，安全要求高的场景请自备攻击样本用 `--liveprobe` 标定
- 摄像头：`CameraSession.ListDevices()` 用 DirectShow 枚举设备（顺序与 OpenCV DSHOW index 一致），`Open` 依次尝试 MSMF → DSHOW 并探测真实画面（全黑帧不算成功）。OpenCV MSMF 默认开硬件转换会导致打开慢（10~40 秒）甚至黑帧，静态构造函数里设 `OPENCV_VIDEOIO_MSMF_ENABLE_HW_TRANSFORMS=0` 后两个设备均实测 1280×720 出帧正常（约 1 秒内打开）；设备被 Windows 相机/设置占用时会返回明确的“画面全黑”原因
- 踩坑：外接 USB 摄像头在 DSHOW 后端请求 1280×720 或显式设分辨率会一直返回全黑帧，MSMF 后端正常；原先只判断 `IsOpened()` 导致预览全黑，现以实际帧亮度校验
- 精度验证仅用少量身份图片（同人余弦 0.75–0.97，异人约 -0.04），大规模场景需用真实业务底库评估阈值
- 模型权重需自行下载放置，不随仓库分发；权重受 InsightFace 非商用许可约束
- **服务端无鉴权**：接口没有登录/权限控制、CORS 允许任意来源，仅按内网 / 个人工具定位设计。**不要直接暴露到公网**；如需外网访问，请在前面加带 HTTPS 的反向代理与账号鉴权
- **Windows 依赖**：`System.Drawing` + DirectML + Kestrel HTTPS，仅 Windows；服务端日志默认只输出 Warning 及以上到控制台

## 验证记录

最近一次验证（2026-12-20 重命名为 `FaceRec.Win` 并同步 `FaceRec.Core` / `FaceRec.Server` 后）：

- `dotnet build FaceRec.sln -c Debug`：0 警告 0 错误
- `bin\Debug\FaceRec.Win\FaceRec.Win.exe --selftest D:/paddle_work/face_test camera`（CPU）：20/20 PASS，exit=0，`== 自测通过 ==`
- `bin\Debug\FaceRec.Win\FaceRec.Win.exe --selftest D:/paddle_work/face_test gpu`（GPU DirectML）：20/20 PASS，exit=0，`== 自测通过 ==`
- `FaceRec.Server` 冒烟（8089/5443）：`/api/health` ok（GPU DirectML，活体已加载）、HTTPS 5443 健康检查 200、Web 首页为 FaceRec 文案；`/api/register` 注册 Obama（活体 1.000），`/api/recognize` 命中 `Obama`（matchScore 1.000）
- 模型位于 `FaceRec.Win\Models`、`bin\Debug\FaceRec.Win\Models` 与 `bin\Debug\FaceRec.Server\Models`：`det_10g.onnx`、`w600k_r50.onnx`、`minifasnet_v2.onnx`（SHA-256 与上表一致）

服务端全量回归（重命名前的 `FaceTest.Server` 版本，脚本与日志在 `D:\paddle_work\face_test\`）：

| 测试 | 脚本 / 日志 | 结果 |
|---|---|---|
| 接口回归（37 项） | `server_test.py` → `server_test_log.txt` | **37/37 PASS**：健康检查、HTTP/HTTPS 静态页、空底库识别、活体开关、坏图/无脸/空名错误路径、注册/同名追加/409 疑似重复/force、底库/缩略图/删除、删除后重识别、4 路并发、阈值 0.999 强制活体失败 fail-closed（识别/注册 403） |
| Web 页面（Chrome headless + 模拟摄像头） | `webui_test/test_web.js` → `webui_test/webui_test_log.txt` | **16/16 PASS**（当时页面含底库区；现已移除 Web 底库管理）：健康芯片、fake 摄像头预览、拍照识别、选图识别、活体开关、重复确认取消/确认 force、同名追加、无横向溢出、无 JS 报错、390px 手机视口 |
| 小程序页面逻辑（Node 模拟 `wx.*` 打真实服务） | `miniprogram_sim.js` | **12/12 PASS**（针对当时 `miniprogram\` 样例；该样例已移除，页面并入 Meals） |
| 小程序 WXML/JSON 静态校验 | 同上脚本内 | 标签闭合、事件处理函数在 JS 中均有定义、JSON 可解析（Meals 页面接入后另行校验通过） |

**未覆盖**：微信开发者工具 / 真机上的实际渲染与相机（本机未导入预览，需人工在开发者工具确认）；真实打印 / 屏幕翻拍攻击样本（与桌面端同一验证缺口）。
