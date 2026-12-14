[![NuGet](https://img.shields.io/nuget/v/ZeroPinyin.svg)](https://www.nuget.org/packages/ZeroPinyin)

# ZeroPinyin

ZeroPinyin 是一个为 **.NET 10+** 设计的高性能、零内存分配的即时中文拼音匹配引擎，同时提供 `net10.0` 与 `net11.0` 双目标构建。

通过将非确定性有限状态自动机 (NFA) 压缩至 `ulong` 位运算，配合现代 C# 的底层内存控制特性（如 `Span<T>`、`ref locals`、`[InlineArray]`），能够在极低延迟下完成数百万行文本的拼音扫描，且搜索过程中不产生垃圾回收与内存分配。

## 📦 安装 ([NuGet](https://www.nuget.org/packages/ZeroPinyin))

```bash
dotnet add package ZeroPinyin
```

## ✨ 主要特性

* **多模式匹配**：支持 `Contains`、`StartsWith`、`EndsWith`、`IsMatch` 和 `CountMatches`。
* **首字母缩写**：支持极简拼音首字母匹配（如搜索 `zg` 匹配 `中国`）。
* **多音字支持**：内置拼音数据来自[pinyin-data](https://github.com/mozillazg/pinyin-data)，支持常见多音字（如 `重庆` 匹配 `chongqing` 和 `zhongqing`）。
* **容错机制**：
  * **模糊音支持**：可选开启声母（zh/z, sh/s, n/l 等）和韵母（an/ang, in/ing 等）的模糊匹配。
  * **中英混拼**：支持中文、拼音、数字混搭搜索（如 `zhong国123` 匹配 `中国123`），且自带同音字容错。
  * **大小写不敏感**：忽略搜索串的大小写。
  * **音调匹配**：支持附加数字音调精确搜索（如 `yang2mao2` 匹配 `羊毛`），搜索串也支持 Unicode 声调符号（如 `yángmáo`）。
  * **叹词音节**：支持成音节鼻音与 ê 韵母（如 `嗯` ← `n`/`ng`、`呣` ← `m`、`哼` ← `hng`、`欸` ← `ê`）。
  * **ü 写法归一**：`ü` 与 `v` 都只在 n/l 后出现（`nü` = `nv`、`lüe` = `lve`）；j/q/x/y 后与零声母位置按《汉语拼音方案》写作 `u`（`xue`、`ju`、`yue`、`yu`），那里写成 `xve`/`xüe`/`yv` 都不是合法拼写，默认不接受；需要兼容输入法 v 写法时用 `SpellingConfig.Lenient`。l/n 后的 `lue`/`nue` 会与 `lu`/`nu` 的拆读冲突，默认同样不接受。
* **匹配定位**：`FindFirstIndex` 返回首个匹配的起始位置，`FindFirstMatch` 返回首个匹配的完整区间（无匹配返回 null），`AllMatches` 零分配枚举所有不重叠匹配区间（支持 `foreach`）——均基于 `System.Range`（`FindFirstIndex` 除外），可直接 `text[range]` 零分配切片，便于高亮与跳转。
* ⚠️ **注意**：由于采用 `ulong` 寄存器作为底层状态机，单次搜索的字符串最大长度被硬性限制为 **63 个字符**，这对于大部分的即时匹配场景已经足够；如需匹配超长文本，建议将搜索串分段后逐段匹配。

## 🛠 技术路线与底层优化

1. **NFA 状态机位运算压缩（Bit-Parallel NFA）**：将搜索关键词编译为扁平化的二维状态掩码矩阵，在单个 `ulong` 内动态计算子集。
2. **零分配搜索 (Zero Allocation)**：
   * 搜索方法全量使用 `ReadOnlySpan<char>`。
   * 循环体内部使用 `ref locals`、`MemoryMarshal` 和 `Unsafe.Add` 规避所有的数组边界检查。
   * 利用 `allows ref struct` 泛型约束，通过 `AlternateLookup` 实现无装箱的 `ReadOnlySpan<char>` 字典缓存查询。
3. **SIMD 硬件加速前置过滤**：利用 .NET 的 `SearchValues<char>`（底层基于向量化指令如 AVX2），在匹配开始前极速跳过不相关的文本，加速在长文本中寻找稀疏匹配项的过程。
4. **极致的内存结构布局**：
   * 在初始化解析拼音字典时，使用 `[InlineArray]` 结合 `[StructLayout(Pack = 1)]`，将多音字状态原位压缩至最小结构体。
   * 利用基于换行符计数的算法提前分配 `Dictionary` 与 `List` 的容量，尽量消除内部数组扩容带来的堆碎片（Gen1/Gen2 回收）。
5. **双目标框架**：同时产出 `net10.0` 与 `net11.0` 程序集；`net11.0` 构建启用 **Runtime Async**（`runtime-async=on`，.NET 11 的运行时异步 V2），async 方法由运行时管理挂起点而非编译器状态机——现有 API 全为同步零分配实现，该开关不参与其执行路径，仅约束未来新增 async API 的编译方式。

## 🚀 快速起步

### 1. 基础用法

```csharp
using ZeroPinyin;

// 自带单例，内部已做好状态机的缓存
var matcher = PinyinMatcher.Default;

// 基础匹配
bool result1 = matcher.Contains("羊毛", "yangmao");   // True
bool result2 = matcher.StartsWith("羊毛", "yang");    // True
bool result3 = matcher.EndsWith("薅羊毛", "mao");     // True

// 首字母缩写与多音字
bool result4 = matcher.Contains("中华人民共和国", "zhrmghg"); // True（首字母缩写）
bool result5 = matcher.Contains("长江", "zhangjiang");       // True（“长”是多音字）

// 中英混拼与模糊音
bool result6 = matcher.Contains("中国", "zhong国");  // True（中英混拼）
bool result7 = matcher.Contains("知识", "zisi");     // True（默认开启模糊音）

// 声调符号与 ü / v 输入
bool result8 = matcher.Contains("羊毛", "yángmáo"); // True（声调符号自动规范化）
bool result9 = matcher.Contains("绿", "lü");        // True（ü 自动归一为 v）
bool result10 = matcher.Contains("学", "xue");      // True（j/q/x/y 后的 üe 按方案写作 ue）
bool result11 = matcher.Contains("学", "xüe");      // False（j/q/x 后规范写作 u，该处没有 ü）
bool result12 = matcher.Contains("玉", "yv");       // False（v 不代替省略两点后的 u，见下方配置）
bool result13 = matcher.Contains("略", "lve");      // True（üe 的键盘 v 写法：v 代替显式 ü）
bool result14 = matcher.Contains("略", "lue");      // False（默认严格：lue 会与 lu+e 冲突，见下方配置）

// 匹配定位：返回 System.Range，可直接零分配切片
int index = matcher.FindFirstIndex("一只羊毛", "yangmao"); // 2（首个匹配的起始位置）
if (matcher.FindFirstMatch("一只羊毛", "yangmao") is Range first) {
    var slice = "一只羊毛".AsSpan()[first]; // "羊毛"，零分配切片（无需 Substring）
}

// AllMatches 支持 foreach 枚举所有不重叠匹配
string text = "羊毛羊毛";
foreach (var range in matcher.AllMatches(text, "yangmao")) {
    // range.Start / range.End 是 Index 类型，取 .Value 得到 int
    Console.WriteLine($"匹配区间: {range.Start.Value}..{range.End.Value}");
    // 输出两行：匹配区间: 0..2 与 匹配区间: 2..4（含起点、不含终点，同 System.Range 语义）
    // 需要起点与长度时：var (start, length) = range.GetOffsetAndLength(text.Length);
}
```

### 2. 自定义模糊音配置

如果你需要严谨的匹配（例如关闭平翘舌模糊音）；`FuzzyConfig` 可以直接传给匹配器，也可以放进 `PinyinConfig` 总配置里：

```csharp
var fuzzyOff = new FuzzyConfig { 
    EnableFuzzyInitials = false, 
    EnableFuzzyFinals = false 
};
var strictMatcher = new PinyinMatcher(HanziPinyinMap.Default, fuzzyOff);

strictMatcher.Contains("知识", "zhishi"); // True
strictMatcher.Contains("知识", "zisi");   // False

// 等价写法：作为总配置的一部分（两者行为一致；null 会解析到 PinyinConfig 重载，即默认配置）
var fullConfig = new PinyinConfig { Fuzzy = fuzzyOff };
var strictMatcher2 = new PinyinMatcher(HanziPinyinMap.Default, fullConfig);
```

### 3. ü 拼写归一配置

《汉语拼音方案》规定：ü 与 j/q/x/y 相拼时省略两点写作 `u`（`xue`、`ju`、`yue`），与 n/l 相拼时两点必须保留（`nǚ`、`lǜe`）。
键盘上没有 ü 键，惯例用 `v` 代替 **显式书写的 ü**（`nǚ` → `nv`、`lǜe` → `lve`）。
因此本库默认只做两件事：

* **显式 ü 只在 n/l 后是规范写法**：`nǚ` = `nv`、`lǜe` = `lve`（键盘 v 写法）；j/q/x/y 后与零声母位置按《方案》写作 `u`（`jue`、`xue`、`yue`、`yu`），那里写成 `xüe`/`jü`/`yüè` 不是合法拼音（`yüè` 不存在，只有 `yuè`），默认不接受；
* **字面 v 只代替显式 ü**：`nv`、`lve` 可用；`xve`、`yv`、`jv` **不等于** `xue`、`yu`、`ju`（这是“v 代替省略两点后的 u”，超出方案写法）。

```csharp
// PinyinConfig.Default 即以下配置（全部容错关闭）
var config = new PinyinConfig {
    Spelling = new SpellingConfig {
        AcceptVForUmlautAfterJqxy = false, // xve ≠ xue、yv ≠ yu、jv ≠ ju
        AcceptUeForUmlautAfterLn = false,  // lue/nue ≠ lve/nve（会与 lu+e、nu+e 撞车）
    }
};
var matcher2 = new PinyinMatcher(HanziPinyinMap.Default, config);

matcher2.Contains("学", "xue");  // True（方案写法）
matcher2.Contains("学", "xüe");  // False（j/q/x 后规范写法是 u，该位置不存在 ü）
matcher2.Contains("学", "xve");  // False（v 不代替省略两点后的 u）
matcher2.Contains("略", "lve");  // True（v 代替显式 ü）
matcher2.Contains("略", "lue");  // False（ue 不等于 üe）

// 需要兼容输入法把 j/q/x/y 后的 ü 打成 v 时：宽松档
var vLenient = new PinyinMatcher(HanziPinyinMap.Default, new PinyinConfig {
    Spelling = SpellingConfig.Lenient
});
vLenient.Contains("学", "xve"); // True（输入法 v 写法）
vLenient.Contains("玉", "yv");  // True
vLenient.Contains("居", "jv");  // True
vLenient.Contains("宣", "xvan");// True

// 部分输入法还把 üe 打成 ue，需要兼容时单独开启
var ueLenient = new PinyinMatcher(HanziPinyinMap.Default, new PinyinConfig {
    Spelling = new SpellingConfig { AcceptUeForUmlautAfterLn = true }
});
ueLenient.Contains("略", "lue");   // True
ueLenient.Contains("略", "lue4");  // True（音调写作尾部数字）
ueLenient.Contains("路", "lue");   // False（lu 类汉字不会被 lue 命中）
```

| 输入 | 含义 | 默认 | `SpellingConfig.Lenient` | 开启 `AcceptUeForUmlautAfterLn` |
|---|---|---|---|---|
| `xue` / `xu` / `ju` / `yue` | 方案写法（ü 省略两点） | ✓ | ✓ | ✓ |
| `xüe` / `xü` / `jü` / `yüè` | j/q/x/y 后写了 ü —— 非规范拼写（方案写作 u） | ✗ | ✓ | ✗ |
| `lve` / `nve` / `nv` / `lv` | v 代替显式 ü | ✓ | ✓ | ✓ |
| `xve` / `xv` / `jv` / `yv` / `xvan` | v 代替省略两点后的 u（输入法写法） | ✗ | ✓ | ✗ |
| `lue` / `nue` | ue 代替 üe（输入法写法） | ✗ | ✗ | ✓ |

数据里的显式 ü 也一律写作 `v`（`lüè` → `lve`、`xüe` → `xve`）；字面 `xve`/`jv`/`lue` 只有在对应开关开启时才归一到 `xue`/`ju`/`lve`。
直接使用 `new PinyinMatcher(数据文本, config)` 可让数据与查询的配置自动保持一致。

### 4. 自定义拼音数据

如果内置拼音数据不满足需求（如需要添加特殊生僻字或自定义发音），可以轻松注入自己的文本：

```csharp
var myData = "U+4E2D: zhong1,zhong4\nU+56FD: guo2"; // 也可使用带声调符号的原始数据，如 "U+4E2D: zhōng,zhòng"
var customMap = new HanziPinyinMap(myData);
var customMatcher = new PinyinMatcher(customMap);
```

## 📊 性能基准测试

以下测试运行于 **GitHub Actions CI**（.NET 10.0 SDK，X64 RyuJIT），对比了在两组来自[PinIn](https://github.com/Towdium/PinIn)的数据集下执行拼音匹配的性能。

* **large.txt**：13.5 MiB，1,000,000 行文本
* **small.txt**：866.0 KiB，37,450 行文本

```
BenchmarkDotNet v0.15.8, Linux Ubuntu 24.04.4 LTS (Noble Numbat)
INTEL XEON PLATINUM 8573C 3.00GHz, 1 CPU, 4 logical and 2 physical cores
.NET SDK 10.0.302
  [Host]     : .NET 10.0.10 (10.0.10, 10.0.1026.32716), X64 RyuJIT x86-64-v4
  Job-XPUURG : .NET 10.0.10 (10.0.10, 10.0.1026.32716), X64 RyuJIT x86-64-v4

IterationCount=10  WarmupCount=5  
```

| Method              | Query   | FileParam | Size      | Lines     | Mean        | Error     | StdDev    | Gen0     | Gen1     | Gen2     | Allocated |
|-------------------- |-------- |---------- |----------:|----------:|------------:|----------:|----------:|---------:|---------:|---------:|----------:|
| **Init**            | **yangmao** | **large.txt** | **13.5 MiB** | **1,000,000** | **18,780.9 μs** | **67.11 μs** | **35.10 μs** |        - |        - |        - | **1546944 B** |
| Contains            | yangmao | large.txt |  13.5 MiB | 1,000,000 | 25,878.0 μs | 58.29 μs | 38.56 μs |        - |        - |        - |         - |
| CountMatches        | yangmao | large.txt |  13.5 MiB | 1,000,000 | 29,061.4 μs | 75.18 μs | 49.73 μs |        - |        - |        - |         - |
| StartsWith          | yangmao | large.txt |  13.5 MiB | 1,000,000 | 8,487.5 μs | 45.30 μs | 29.97 μs |        - |        - |        - |         - |
| EndsWith            | yangmao | large.txt |  13.5 MiB | 1,000,000 | 25,481.9 μs | 85.10 μs | 44.51 μs |        - |        - |        - |         - |
| IsMatch             | yangmao | large.txt |  13.5 MiB | 1,000,000 | 8,308.2 μs | 38.16 μs | 25.24 μs |        - |        - |        - |         - |
| FindFirstIndex      | yangmao | large.txt |  13.5 MiB | 1,000,000 | 29,913.8 μs | 72.85 μs | 43.35 μs |        - |        - |        - |         - |
| FindFirstMatch      | yangmao | large.txt |  13.5 MiB | 1,000,000 | 30,854.9 μs | 177.27 μs | 105.49 μs |        - |        - |        - |         - |
| AllMatches          | yangmao | large.txt |  13.5 MiB | 1,000,000 | 30,944.1 μs | 111.21 μs | 73.56 μs |        - |        - |        - |         - |
| ColdCompile         | yangmao | large.txt |  13.5 MiB | 1,000,000 | 298.2 μs | 14.08 μs | 9.32 μs |        - |        - |        - | 981968 B |
| MultiThreadCacheHit | yangmao | large.txt |  13.5 MiB | 1,000,000 | 26,494.8 μs | 214.29 μs | 127.52 μs |        - |        - |        - | 3904 B |
| **Init**            | **yangmao** | **small.txt** | **866.0 KiB** |    **37,450** | **18,866.3 μs** | **45.65 μs** | **27.17 μs** | **62.5000** | **62.5000** | **62.5000** | **1547300 B** |
| Contains            | yangmao | small.txt | 866.0 KiB |    37,450 | 1,084.1 μs | 3.88 μs | 2.56 μs |        - |        - |        - |         - |
| CountMatches        | yangmao | small.txt | 866.0 KiB |    37,450 | 1,123.0 μs | 4.38 μs | 2.90 μs |        - |        - |        - |         - |
| StartsWith          | yangmao | small.txt | 866.0 KiB |    37,450 | 258.9 μs | 0.60 μs | 0.40 μs |        - |        - |        - |         - |
| EndsWith            | yangmao | small.txt | 866.0 KiB |    37,450 | 671.8 μs | 5.49 μs | 3.63 μs |        - |        - |        - |         - |
| IsMatch             | yangmao | small.txt | 866.0 KiB |    37,450 | 248.2 μs | 1.25 μs | 0.74 μs |        - |        - |        - |         - |
| FindFirstIndex      | yangmao | small.txt | 866.0 KiB |    37,450 | 1,259.5 μs | 6.80 μs | 4.05 μs |        - |        - |        - |         - |
| FindFirstMatch      | yangmao | small.txt | 866.0 KiB |    37,450 | 1,284.2 μs | 4.60 μs | 3.04 μs |        - |        - |        - |         - |
| AllMatches          | yangmao | small.txt | 866.0 KiB |    37,450 | 1,281.1 μs | 4.11 μs | 2.45 μs |        - |        - |        - |         - |
| ColdCompile         | yangmao | small.txt | 866.0 KiB |    37,450 | 315.2 μs | 19.92 μs | 13.18 μs |        - |        - |        - | 981968 B |
| MultiThreadCacheHit | yangmao | small.txt | 866.0 KiB |    37,450 | 19,072.9 μs | 159.42 μs | 94.87 μs |        - |        - |        - | 3904 B |

<details>
<summary><b>点击查看数据字段说明</b></summary>

```text
  Query     : 测试使用的拼音
  FileParam : 测试使用的文本文件
  Size      : 测试文本的大小
  Lines     : 测试文本的行数，每行单独调用匹配方法
  Mean      : 所有测量结果的算术平均值
  Error     : 99.9%置信区间的一半
  StdDev    : 所有测量结果的标准差
  Gen0      : 每1000次操作中第0代垃圾回收次数
  Gen1      : 每1000次操作中第1代垃圾回收次数
  Gen2      : 每1000次操作中第2代垃圾回收次数
  Allocated : 单次操作分配的内存（仅托管内存，包含所有分配，1KB = 1024B）
  1 μs      : 1微秒（0.000001秒）
  ColdCompile      : 缓存未命中时编译一个全新查询（模拟输入法每按键的新词条）
  MultiThreadCacheHit : 8 线程并发各轮换 64 个已缓存查询，总 800,000 次命中
```
</details>

### 测试结论说明：
* **`Init`（初始化）**：构建`HanziPinyinMap`与`PinyinMatcher`耗时约 **19ms**，一次性分配约 **1.48 MiB** 内存，此后字典数据常驻内存供复用。
* **`ColdCompile`（冷编译）**：缓存未命中时编译新查询约 **0.30ms**、分配约 **959 KB**。
* **`MultiThreadCacheHit`（多线程缓存命中）**：8 线程并发共享同一匹配器（总 800,000 次命中）约 **19-26ms**（两参数行差异受共享租户负载影响）。
* **`FindFirstIndex`/`FindFirstMatch`/`AllMatches`（匹配定位）**：large 文本上约 **30-31ms**（约为 `Contains` 的 1.2 倍），全程零内存分配；区间基于 `System.Range`，可直接 `text[range]` 零分配切片。
* **搜索过程（Allocated = `-`）**：搜索方法执行时堆内存分配为 **0 Byte**，高频并发搜索不产生垃圾回收压力。
* **高吞吐量**：100 万行（13.5 MiB）文本的 `Contains` 遍历约 **25ms**（每秒可扫描近 4000 万行）。

> 注：CI runner 为共享租户，不同运行的 CPU 型号与频率存在差异（AMD EPYC 7763/9V74、Intel Xeon 6973P-C/8573C 等），跨运行绝对数值波动可达 ±15%。

## 📦 依赖与兼容性

* 运行时：**.NET 10.0+**。
* 语言版本：**C# 14+**。
* 无第三方依赖。
* 内置[pinyin-data](https://github.com/mozillazg/pinyin-data)的拼音数据文件（约 4.4 万汉字），也可使用自定义拼音数据构建`HanziPinyinMap`。

## 📄 开源协议

本项目采用 [MIT License](LICENSE) 开源协议。
