# FaceRec

基于 **InsightFace（SCRFD 检测 + ArcFace R50 特征）+ MiniFASNet-V2 静默活体** 的 Windows 桌面人脸 1:N 注册与识别工具（WPF / .NET 8 / x64）。

定位：个人非商用、万人规模底库的离线人脸注册 + 拍照/选图识别。检测、特征提取、活体判定、检索全部在本机完成，不联网、不上传。

## 功能

- **人脸注册与识别**（「人脸注册与识别」页）
  - 图像来源：`打开图片`（jpg / jpeg / bmp / png）或 `打开摄像头`（1280×720 预览）→ `拍照并识别`
  - `检测人脸`：SCRFD-10G 输出人脸框 + 5 点关键点（眼、鼻、嘴角），右侧列表可点选当前人脸
  - `识别选中/全部人脸`：ArcFace R50 提取 512 维归一化特征，与底库做余弦相似度 1:N 检索，给出判定结果与 Top5 候选
  - `注册选中人脸`：填姓名后入库；同名自动追加样脸；与底库其他人相似度 ≥ 0.55 时弹窗二次确认，防重复注册
  - 滑动条调整 **1:N 判定阈值**（默认 0.50）；勾选 **GPU 推理（DirectML）** 可切换 CPU / GPU
  - **静默活体检测**（默认开启）：不做动作交互，单帧判断真实人脸 / 打印照片 / 屏幕翻拍；真实人脸概率高于阈值（默认 0.60，可调 0.30–0.95）才放行，否则拒绝识别与注册（fail-closed）
  - 活体模型 `minifasnet_v2.onnx` 缺失时不影响检测与识别，界面会提示未启用活体
- **底库管理**（「底库管理」页）
  - 查看人员列表（缩略图、姓名、编号、样脸数、来源）
  - 删除选中人员 / 清空底库 / 更换底库目录 / 重新加载
  - 内置 1:N 检索压测：1,000 / 10,000 / 50,000 人随机特征建索引并跑 100 次 Top5
- **命令行自测**：`--selftest` 一键跑 20 项断言（模型校验、检测、特征、识别、静默活体、底库读写、检索压测、摄像头抓帧）；`--liveprobe` 可打印每张脸的三类活体概率

## 环境要求

- Windows 10 / 11 x64
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)（仅构建需要；运行可用 .NET 8 Desktop Runtime）
- 摄像头可选（无摄像头可用「打开图片」走完整流程）
- GPU 可选：支持 DirectML 的显卡可提速；驱动不支持时会自动回退 CPU 并提示原因
- 原生依赖若启动报缺 DLL，安装 [Visual C++ 2015–2022 x64 运行库](https://aka.ms/vs/17/release/vc_redist.x64.exe)

NuGet 依赖见 `FaceRec/FaceRec.csproj`：

| 包 | 版本 | 用途 |
|---|---|---|
| `Microsoft.ML.OnnxRuntime.DirectML` | 1.19.2 | ONNX 推理（CPU / DirectML GPU） |
| `OpenCvSharp4.Extensions` + `OpenCvSharp4.runtime.win` | 4.13.0.20261107 | 摄像头采集与图像处理 |
| `Paway.Model` | 1.6.7 | 窗口 / MVVM 基座（含 `Paway.WPF`、`CommunityToolkit.Mvvm`） |

## 模型文件

项目源码**不携带**模型，构建也不会拷贝；请把模型放到**程序根目录（`FaceRec.exe` 同级）的 `Models\` 文件夹**：

```
FaceRec.exe
Models\
  ├─ det_10g.onnx        # SCRFD-10G 人脸检测，约 16.1 MB
  ├─ w600k_r50.onnx      # ArcFace R50 特征提取，约 166.3 MB
  └─ minifasnet_v2.onnx  # MiniFASNet-V2 静默活体，约 1.7 MB（可选，缺则退化为无活体）
```

程序启动时按「`exe目录\Models` → 向上逐级查找 `Models` / `FaceRec\Models` → 当前目录」定位，因此模型放在 `Models\` 文件夹下即可（直接散放在 `exe` 根目录认不到）。缺失或文件残缺（下载中断）会给出中文提示。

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
# 编译（x64 Debug），产物在 FaceRec/FaceRec/bin/Debug
dotnet build FaceRec/FaceRec.csproj -c Debug

# 运行（首次运行前把 Models 文件夹放到 bin/Debug 下）
FaceRec/bin/Debug/FaceRec.exe
```

`FaceRec.csproj` 已设 `<Optimize>true</Optimize>`（Debug 也开 JIT 优化），保证 SIMD 检索速度，不要关闭。

### 命令行自测

```bash
# 需要模型目录可解析；图片目录默认 D:\paddle_work\face_test，可传参指定
FaceRec.exe --selftest [图片目录] [camera] [gpu]

# 诊断：打印目录下每张脸的三类活体概率（真实 / 打印 / 翻拍）
FaceRec.exe --liveprobe [图片目录] [gpu]
```

- 图片目录需包含 `obama.jpg` / `obama2.jpg` / `biden.jpg` / `two_people.jpg`（缺某张会跳过）
- `camera`：额外测摄像头打开并抓 3 帧
- `gpu`：用 DirectML 推理（否则 CPU）
- 结果打印到控制台并写入输出目录 `selftest_result.txt`，退出码 `0` 表示全部通过（共 20 项断言，含静默活体放行/活体模型缺失用例）

## 使用流程

1. 启动 `FaceRec.exe`，默认进入「人脸注册与识别」页（首次访问自动加载模型与底库）
2. 注册：`打开图片` 或 `打开摄像头` → `拍照并识别` → `检测人脸` → 在右侧列表选中目标人脸 → 左侧填姓名 → `注册选中人脸`
3. 识别：换一张图 / 重新拍照 → 点 `识别选中/全部人脸`，右侧显示判定结果（是否命中、姓名、相似度与阈值）及 Top5 候选
4. 管理：切到「底库管理」查看 / 删除 / 清空人员、更换底库目录、跑检索压测

### 底库存储

- 默认目录：`exe目录\Gallery\`（`gallery.bin` + `thumbs\<id>.jpg` 缩略图），可在底库页 `更换目录`
- `gallery.bin` 为二进制存储归一化特征、姓名、编号、时间与缩略图相对路径；文件损坏会报错提示
- 每条特征为 512 维 float（L2 归一化），1 万人约 20 MB

## 算法与性能

- 检测：SCRFD-10G，输入 640×640
- 对齐与特征：5 点关键点相似变换裁剪 112×112 → ArcFace w600k_r50 → 512 维 L2 归一化向量
- 检索：`FlatIndex` 扁平 `float[]` + `Vector<float>` SIMD 暴力点积余弦，同一人只保留最高分，Top5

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

## 项目结构

```
FaceRec/
├─ FaceRec.sln
├─ FaceRec/
│  ├─ FaceRec.csproj
│  ├─ App.xaml(.cs)          # 启动入口，处理 --selftest
│  ├─ MainWindow.xaml(.cs)   # 主窗口（Paway.WPF WindowEXT）
│  ├─ MainWindowModel.cs     # 标题与两个标签页的分发
│  ├─ SelfTest.cs            # 20 项命令行自测与 --liveprobe
│  ├─ Pages/
│  │  ├─ FacePage.xaml(.cs)    # 人脸注册与识别
│  │  └─ GalleryPage.xaml(.cs) # 底库管理与压测
│  └─ Method/
│     ├─ FaceEngine.cs       # 引擎门面：检测 / 特征 / 活体 / 对齐 / 释放
│     ├─ LivenessDetector.cs # MiniFASNet-V2 静默活体（ONNX，CPU）
│     ├─ ScrfdDetector.cs    # SCRFD-10G 检测（ONNX）
│     ├─ ArcFaceEmbedder.cs  # ArcFace R50 特征（ONNX）
│     ├─ FaceContext.cs      # 进程级共享引擎与底库、阈值常量
│     ├─ FaceGallery.cs      # 底库读写（gallery.bin + thumbs）
│     ├─ FlatIndex.cs        # SIMD 扁平 1:N 检索
│     ├─ FaceImage.cs        # 位图加载 / 24bpp 转换
│     ├─ FaceDraw.cs         # 检测框 / 关键点 / 结果绘制
│     ├─ CameraSession.cs    # OpenCV 摄像头（DSHOW → MSMF → ANY）
│     ├─ ModelPaths.cs       # 模型定位与完整性校验
│     └─ FaceTypes.cs        # FaceBox / FaceDetectResult / FaceMatch
```

## 已知限制

- **活体为单帧静默活体**：按检测框中心 2.7 倍边长裁方形→80×80（BGR 0~255）判断真实/打印/翻拍，不做动作交互；未用真实打印照片与屏幕翻拍样本实测阈值，安全要求高的场景请自备攻击样本用 `--liveprobe` 标定
- 摄像头：`CameraSession` 依次尝试 DSHOW → MSMF → ANY；本机集成摄像头可打开 1280×720 并抓帧，但测试环境下画面无人脸，摄像头拍摄命中识别尚未实测
- 精度验证仅用少量身份图片（同人余弦 0.75–0.97，异人约 -0.04），大规模场景需用真实业务底库评估阈值
- 模型权重需自行下载放置，不随仓库分发；权重受 InsightFace 非商用许可约束

## 验证记录

最近一次验证（2026-12-20 合入静默活体版后）：

- `dotnet build FaceRec/FaceRec.csproj -c Debug`：0 警告 0 错误
- `FaceRec.exe --selftest D:/paddle_work/face_test camera`（CPU）：20/20 PASS，exit=0，`== 自测通过 ==`
- `FaceRec.exe --selftest D:/paddle_work/face_test gpu`（GPU DirectML）：20/20 PASS，exit=0，`== 自测通过 ==`
- 模型位于 `bin/Debug/Models`：`det_10g.onnx`、`w600k_r50.onnx`、`minifasnet_v2.onnx`（SHA-256 均与上表一致）
