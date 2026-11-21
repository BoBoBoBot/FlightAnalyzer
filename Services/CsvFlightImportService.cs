using System.Globalization;
using System.IO;
using System.Text;
using FlightAnalyzer.Models;

namespace FlightAnalyzer.Services;

public interface IFlightImportService
{
    /// <summary>
    /// 导入CSV，支持进度回调
    /// </summary>
    /// <param name="subtractFirstRowTime">
    /// 时间列是否减去首行转为相对秒数（设置里的"时间格式首行差值"）。
    /// false 时保留原始绝对时间（如 yyyy-MM-dd HH:mm:ss 折算的秒数）。
    /// </param>
    FlightData Import(string filePath, IProgress<double>? progress = null, bool subtractFirstRowTime = true);
}

public class CsvFlightImportService : IFlightImportService
{
    /// <summary>
    /// 注册编码提供器（.NET 默认不包含 GB2312）
    /// </summary>
    static CsvFlightImportService()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public FlightData Import(string filePath, IProgress<double>? progress = null, bool subtractFirstRowTime = true)
    {
        var flight = new FlightData
        {
            Name = Path.GetFileNameWithoutExtension(filePath),
            FilePath = filePath
        };

        var encoding = DetectEncoding(filePath);
        var totalBytes = new FileInfo(filePath).Length;
        long bytesRead = 0;

        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 256 * 1024);
        using var reader = new StreamReader(stream, encoding);

        // 读取表头行
        var headerLine = reader.ReadLine();
        if (string.IsNullOrWhiteSpace(headerLine))
            throw new InvalidOperationException("CSV文件为空");

        // 检测分隔符
        char delimiter = DetectDelimiter(headerLine);

        // 解析表头，同时检测新格式 ${列名}[RC公式]
        var rawHeaders = headerLine.Split(delimiter)
            .Select((h, i) =>
            {
                var name = h.Trim().Trim('"');
                return string.IsNullOrWhiteSpace(name) ? $"Column_{i}" : name;
            })
            .ToList();

        // 预解析计算列表头（新格式: ${name}[rcFormula]）
        var computedFromHeader = new Dictionary<int, (string Name, string RcFormula)>();
        for (int i = 0; i < rawHeaders.Count; i++)
        {
            var (name, formula, isComputed) = FlightData.ParseComputedHeader(rawHeaders[i]);
            if (isComputed)
            {
                rawHeaders[i] = name;   // 表头替换为纯列名
                computedFromHeader[i] = (name, formula);
            }
        }

        // 去重：重复列名加 _1, _2, ... 后缀
        var headers = DeduplicateHeaders(rawHeaders);

        // 记录列顺序
        flight.ColumnOrder = new List<string>(headers);

        // 记录从表头解析出的计算列（去重后列名可能变化，需重新映射）
        var computedColByName = new Dictionary<string, string>(); // name → rcFormula
        for (int i = 0; i < rawHeaders.Count; i++)
        {
            if (computedFromHeader.TryGetValue(i, out var info))
            {
                // 去重后的名字
                string finalName = DeduplicateName(rawHeaders, i);
                computedColByName[finalName] = info.RcFormula;
            }
        }

        bytesRead += encoding.GetByteCount(headerLine) + 2;

        // 初始化列数据容器
        var columnData = new Dictionary<string, List<double>>();
        var columnIsRcFormula = new Dictionary<string, bool>();
        var columnRcFormula = new Dictionary<string, string>();
        var columnAbsoluteTicks = new Dictionary<string, List<long?>>();
        foreach (var h in headers)
        {
            columnData[h] = new List<double>(65536);
            columnIsRcFormula[h] = !computedColByName.ContainsKey(h);
            columnRcFormula[h] = string.Empty;
            columnAbsoluteTicks[h] = new List<long?>(65536);
        }
        int rowCount = 0;

        // 列类型统计：按时间格式解析成功的次数 / 按纯数字解析成功的次数
        var columnTimeHits = new Dictionary<string, int>();
        var columnNumberHits = new Dictionary<string, int>();


        // 流式逐行读取
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;

            var values = line.Split(delimiter);
            for (int i = 0; i < headers.Count; i++)
            {
                // 行尾缺字段时按空单元格处理（解析为NaN），保证各列长度与行数对齐
                string trimmed = i < values.Length ? values[i].Trim() : string.Empty;
                string colName = headers[i];

                // 与 columnData 对齐：每个单元格占一个位置，绝对时间行随后填 Ticks
                columnAbsoluteTicks[colName].Add(null);

                // 表头已识别为计算列 → 直接按数值解析
                if (computedColByName.ContainsKey(colName))
                {
                    if (double.TryParse(trimmed, NumberStyles.Any, CultureInfo.InvariantCulture, out double val))
                        columnData[colName].Add(val);
                    else
                        columnData[colName].Add(double.NaN);
                }
                // 旧格式兼容：检测RC公式占位列
                else if (columnIsRcFormula[colName] && trimmed.StartsWith("$[") && trimmed.EndsWith(']'))
                {
                    if (string.IsNullOrEmpty(columnRcFormula[colName]))
                        columnRcFormula[colName] = trimmed;
                    columnData[colName].Add(double.NaN); // 占位
                }
                else
                {
                    columnIsRcFormula[colName] = false;

                    if (double.TryParse(trimmed, NumberStyles.Any, CultureInfo.InvariantCulture, out double val))
                    {
                        columnData[colName].Add(val);
                        columnNumberHits[colName] = columnNumberHits.GetValueOrDefault(colName) + 1;
                    }
                    else
                    {
                        TimeParsed? parsed = ParseTimeString(trimmed);
                        if (parsed.HasValue)
                        {
                            columnData[colName].Add(parsed.Value.Seconds);
                            columnTimeHits[colName] = columnTimeHits.GetValueOrDefault(colName) + 1;

                            // 记录原字符串的小数位，显示时按原精度还原（不按缩放截小数）
                            int decimals = CountTimeDecimals(trimmed);
                            if (decimals > flight.StringTimeDecimals.GetValueOrDefault(colName))
                                flight.StringTimeDecimals[colName] = decimals;

                            if (parsed.Value.Ticks.HasValue)
                                columnAbsoluteTicks[colName][^1] = parsed.Value.Ticks;
                        }
                        else
                            columnData[colName].Add(double.NaN);
                    }
                }
            }

            bytesRead += encoding.GetByteCount(line) + 2;
            rowCount++;

            if (rowCount % 10000 == 0)
                progress?.Report((double)bytesRead / totalBytes);
        }

        progress?.Report(1.0);

        // 标记时间列：该列文本以时间格式解析为主（时间命中数不少于数字命中数）
        foreach (var colName in headers)
        {
            int timeHits = columnTimeHits.GetValueOrDefault(colName);
            if (timeHits == 0) continue;

            int numberHits = columnNumberHits.GetValueOrDefault(colName);
            if (timeHits >= numberHits)
            {
                flight.TimeColumns.Add(colName);
                // 只有从文本解析出的时间列沿用自己的时间格式；数值时间戳不进这里，
                // 默认按原始数值显示，除非用户在图例标签右键手动切换。
                flight.StringTimeColumns.Add(colName);
            }
        }

        // 设置时间轴（用行号或第一列）
        string firstCol = headers[0];
        bool looksLikeTime = columnData[firstCol].Count > 2
            && columnData[firstCol].Take(100).All(v => !double.IsNaN(v));

        // 纯数值时间列：列名带时间语义（Time / TimeMs / TimeUs / 时间…）且单调不减时，
        // 按列名单位换算成秒后再作为时间列（TimeUs 的微秒 ÷1e6、TimeMs 的毫秒 ÷1e3）。
        // 换算后量级正常，坐标轴既能显示时间格式，也不会出现 1327:59:26 或几百个刻度。
        foreach (var colName in headers)
        {
            if (flight.TimeColumns.Contains(colName)) continue;
            if (columnTimeHits.GetValueOrDefault(colName) > 0) continue;
            if (!TryGetTimeUnitFactor(colName, out double unitFactor)) continue;
            if (!columnData.TryGetValue(colName, out var colValues) || colValues.Count < 3) continue;

            // 前 100 行必须无缺失且单调不减，避免把"看起来像时间"的普通列误判
            var sample = colValues.Take(Math.Min(100, colValues.Count)).ToArray();
            if (sample.Any(double.IsNaN)) continue;

            bool monotonic = true;
            for (int i = 1; i < sample.Length; i++)
            {
                if (sample[i] < sample[i - 1])
                {
                    monotonic = false;
                    break;
                }
            }
            if (!monotonic) continue;

            if (unitFactor != 1.0)
            {
                for (int i = 0; i < colValues.Count; i++)
                {
                    if (!double.IsNaN(colValues[i]))
                        colValues[i] *= unitFactor;
                }
                // 记录还原系数：用户右键选"原始数据类型"时，单位要套在原始值上，
                // 而不是套在已归一化成秒的存储值上。
                flight.RawValueFactors[colName] = 1.0 / unitFactor;
            }

            flight.TimeColumns.Add(colName);
        }

        // Unix 秒绝对时间列（如 1728000000）：值域 1e9~1e11 且单调不减，
        // 标为绝对时间列 —— 轴与图例直接显示日期时间，且不做"减首行"归一化
        foreach (var colName in headers)
        {
            if (!columnData.TryGetValue(colName, out var colValues) || colValues.Count < 3) continue;

            var sample = colValues.Take(Math.Min(100, colValues.Count)).ToArray();
            if (sample.Any(double.IsNaN)) continue;

            double? scale = DetectUnixTimeScale(sample[0]);
            if (!scale.HasValue) continue;

            bool monotonicUnix = true;
            for (int i = 1; i < sample.Length; i++)
            {
                if (sample[i] < sample[i - 1])
                {
                    monotonicUnix = false;
                    break;
                }
            }
            if (!monotonicUnix) continue;

            flight.AbsoluteTimeColumns.Add(colName);
            flight.AbsoluteTimeScales[colName] = scale.Value;
            flight.TimeColumns.Add(colName);
        }

        // 时间列处理：默认减去该列首行转为相对秒数（设置项"时间格式首行差值"可关闭）
        foreach (var colName in flight.TimeColumns)
        {
            // 绝对时间列保留原始 Unix 秒，否则日期信息会被"减首行"抹掉
            if (flight.AbsoluteTimeColumns.Contains(colName)) continue;
            if (!columnData.TryGetValue(colName, out var list) || list.Count == 0) continue;

            var ticksList = columnAbsoluteTicks[colName];

            // ① yyyy-MM-dd HH:mm:ss 这类绝对时间：用 Ticks 整数运算，避免 6.4e10 量级的浮点误差
            int firstTickIdx = ticksList.FindIndex(t => t.HasValue);
            if (firstTickIdx >= 0)
            {
                long baseTicks = ticksList[firstTickIdx]!.Value;
                // 只有减首行时存储值才是相对秒数，需要起点还原时间；
                // 关闭差值时存储值已是绝对秒数，不能再叠加起点。
                if (subtractFirstRowTime)
                    flight.TimeColumnStartTimes[colName] = new DateTime(baseTicks);

                // 关闭差值时原点取 0，即保留原始绝对时间
                long origin = subtractFirstRowTime ? baseTicks : 0;

                for (int i = 0; i < list.Count && i < ticksList.Count; i++)
                {
                    if (ticksList[i].HasValue)
                        list[i] = (ticksList[i]!.Value - origin) / (double)TimeSpan.TicksPerSecond;
                }
                continue;
            }

            // ② 纯数值的时间戳（如 Unix 秒，>1e9）也按相对首行处理
            if (!subtractFirstRowTime) continue;

            int firstValid = list.FindIndex(v => !double.IsNaN(v));
            if (firstValid < 0) continue;

            double baseValue = list[firstValid];
            if (baseValue <= 1e9) continue;

            for (int i = 0; i < list.Count; i++)
            {
                if (!double.IsNaN(list[i]))
                    list[i] -= baseValue;
            }
        }

        // ±∞ 无法参与坐标轴计算，统一按缺失值处理
        foreach (var list in columnData.Values)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (double.IsInfinity(list[i]))
                    list[i] = double.NaN;
            }
        }

        flight.Time = looksLikeTime
            ? columnData[firstCol].ToArray()
            : Enumerable.Range(0, rowCount).Select(i => (double)i).ToArray();

        // 将 List<double> 转为 double[] 并存入 Parameters
        foreach (var colName in headers)
        {
            if (computedColByName.TryGetValue(colName, out var rcFormula))
            {
                // 新格式：表头已含公式，数据行为数值
                flight.Parameters[colName] = columnData[colName].ToArray();
                flight.ComputedColumnRcFormulas[colName] = rcFormula;
            }
            else if (columnIsRcFormula[colName] && !string.IsNullOrEmpty(columnRcFormula[colName]))
            {
                // 旧格式兼容：RC公式在数据行中
                flight.Parameters[colName] = columnData[colName].ToArray();
                flight.ComputedColumnRcFormulas[colName] = columnRcFormula[colName];
            }
            else
            {
                flight.Parameters[colName] = columnData[colName].ToArray();
            }
        }

        // 计算列实时求值（此时 Parameters 已全部就绪，带插值支持）
        var interpCtx = FormulaParser.BuildInterpolationContext(flight.Parameters);
        // 合并新格式和旧格式的计算列
        var allComputedColumns = new HashSet<string>(computedColByName.Keys);
        foreach (var colName in headers)
            if (columnIsRcFormula[colName] && !string.IsNullOrEmpty(columnRcFormula[colName]))
                allComputedColumns.Add(colName);

        foreach (var colName in allComputedColumns)
        {
            int colIndex = headers.IndexOf(colName);
            string rcFormula = computedColByName.TryGetValue(colName, out var f)
                ? f : columnRcFormula[colName];
            flight.Parameters[colName] = FormulaParser.EvaluateColumn(rcFormula, colIndex, flight.Parameters, headers, interpCtx);

            // 反向转换为 ${列名} 格式存入 ComputedColumnFormulas（用于编辑公式展示）
            if (!flight.ComputedColumnFormulas.ContainsKey(colName))
            {
                flight.ComputedColumnFormulas[colName] = FormulaParser.ConvertRcToColumnFormat(
                    rcFormula, headers, colIndex);
            }
        }

        return flight;
    }

    /// <summary>
    /// 列名去重：重复的加 _1, _2, ... 后缀
    /// </summary>
    private static List<string> DeduplicateHeaders(List<string> rawHeaders)
    {
        var result = new List<string>(rawHeaders.Count);
        var nameCount = new Dictionary<string, int>();

        foreach (var name in rawHeaders)
        {
            if (nameCount.TryGetValue(name, out int count))
            {
                nameCount[name] = count + 1;
                result.Add($"{name}_{count}");
            }
            else
            {
                nameCount[name] = 1;
                result.Add(name);
            }
        }

        return result;
    }

    /// <summary>获取单个列名去重后的结果（与 DeduplicateHeaders 一致）</summary>
    private static string DeduplicateName(List<string> rawHeaders, int index)
    {
        string name = rawHeaders[index];
        int count = 0;
        for (int i = 0; i < index; i++)
            if (rawHeaders[i] == name) count++;
        return count == 0 ? name : $"{name}_{count}";
    }

    /// <summary>时间解析结果：秒数 + 原始绝对时间 Ticks（仅绝对时间格式时非空）</summary>
    private readonly record struct TimeParsed(double Seconds, long? Ticks);

    /// <summary>严格匹配的日期时间格式（补零形式，解析最快）</summary>
    private static readonly string[] StrictDateTimeFormats =
    [
        "yyyy-MM-dd HH:mm:ss.fff",
        "yyyy-MM-dd HH:mm:ss.ff",
        "yyyy-MM-dd HH:mm:ss.f",
        "yyyy-MM-dd HH:mm:ss",
        "yyyy/MM/dd HH:mm:ss.fff",
        "yyyy/MM/dd HH:mm:ss.ff",
        "yyyy/MM/dd HH:mm:ss.f",
        "yyyy/MM/dd HH:mm:ss",
        "yyyy-MM-ddTHH:mm:ss.fff",
        "yyyy-MM-ddTHH:mm:ss",
    ];

    /// <summary>统计时间字符串里"秒"的小数位（最多 6 位），用于按原始精度显示</summary>
    private static int CountTimeDecimals(string input)
    {
        int colon = input.LastIndexOf(':');
        if (colon < 0) return 0;
        int dot = input.IndexOf('.', colon);
        if (dot < 0 || dot + 1 >= input.Length) return 0;

        int digits = 0;
        while (dot + 1 + digits < input.Length && char.IsDigit(input[dot + 1 + digits]) && digits < 6)
            digits++;
        return digits;
    }

    /// <summary>
    /// 解析时间格式字符串为秒数。
    /// 支持：完整日期时间（严格补零形式 + 宽松形式，含不补零、AM/PM、时区、中文日期）、
    /// HH:MM:SS.sss、MM:SS.s。
    /// 绝对时间返回 Ticks 折算的秒数，由 Import 统一减去该列首行值转为相对秒数。
    /// </summary>
    private static TimeParsed? ParseTimeString(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return null;

        // 完整日期时间：必须同时含 ':'（纯日期没有时间信息，不当作时间列）
        // 例: 2026-06-03 09:04:34.180 / 2026-06-03 9:04:34 / 2026/6/3 9:04:34 AM / 2026-06-03T09:04:34.123Z
        if (input.Length > 10 && input.Contains(':') && (input.Contains(' ') || input.Contains('T')))
        {
            if (DateTime.TryParseExact(input, StrictDateTimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            {
                return new TimeParsed(0, dt.Ticks);
            }

            // 宽松解析统一取"墙钟时间"（DateTimeOffset.DateTime 不做时区换算），
            // 否则同一列里 2026-06-03T09:04:38Z 与 2026-06-03 09:04:34 会差出时区偏移
            if (DateTimeOffset.TryParse(input, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var dto)
                || DateTimeOffset.TryParse(input, CultureInfo.CurrentCulture, DateTimeStyles.AllowWhiteSpaces, out dto))
            {
                return new TimeParsed(0, dto.DateTime.Ticks);
            }
        }

        var parts = input.Split(':');

        // HH:MM:SS.sss 格式（3个部分）
        if (parts.Length == 3)
        {
            if (int.TryParse(parts[0], out int hours) &&
                int.TryParse(parts[1], out int minutes) &&
                double.TryParse(parts[2], NumberStyles.Any, CultureInfo.InvariantCulture, out double seconds))
            {
                return new TimeParsed(hours * 3600.0 + minutes * 60.0 + seconds, null);
            }
        }
        // MM:SS.s 格式（2个部分）
        else if (parts.Length == 2)
        {
            if (int.TryParse(parts[0], out int minutes) &&
                double.TryParse(parts[1], NumberStyles.Any, CultureInfo.InvariantCulture, out double seconds))
            {
                return new TimeParsed(minutes * 60.0 + seconds, null);
            }
        }

        return null;
    }

    /// <summary>
    /// 判断数值是否落在 Unix 时间戳区间，返回"值 × 系数 = 秒"的系数：
    /// 秒(~1e9)、毫秒(~1e12)、微秒(~1e15)。判定区间取 1992~2128 年，避免把普通大数误判。
    /// </summary>
    public static double? DetectUnixTimeScale(double value)
    {
        if (value >= 7e8 && value <= 5e9) return 1.0;
        if (value >= 7e11 && value <= 5e12) return 1e-3;
        if (value >= 7e14 && value <= 5e15) return 1e-6;
        return null;
    }

    /// <summary>
    /// 按列名判断时间列的单位：秒(s)/毫秒(ms)/微秒(us)/纳秒(ns)。
    /// 不是时间列返回 false。单位只从列名读取，猜不到就按秒处理。
    /// </summary>
    private static bool TryGetTimeUnitFactor(string name, out double factor)
    {
        factor = 1;

        string n = name.Trim().ToLowerInvariant();
        bool timeLike = n is "t" or "time" or "ms" or "us" or "µs"
                        || n.Contains("time") || n.Contains("时间") || n.Contains("时刻");
        if (!timeLike) return false;

        if (n.EndsWith("us") || n.EndsWith("µs") || n.Contains("微秒"))
            factor = 1e-6;
        else if (n.EndsWith("ms") || n.Contains("毫秒"))
            factor = 1e-3;
        else if (n.EndsWith("ns") || n.Contains("纳秒"))
            factor = 1e-9;

        return true;
    }

    private static char DetectDelimiter(string headerLine)
    {
        var candidates = new[] { ',', ';', '\t', '|' };
        return candidates.OrderByDescending(c => headerLine.Count(ch => ch == c)).First();
    }

    /// <summary>检测文件编码（供外部调用）</summary>
    public static Encoding DetectEncodingStatic(string filePath) => DetectEncoding(filePath);

    private static Encoding DetectEncoding(string filePath)
    {
        var bom = new byte[4];
        using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            _ = fs.Read(bom, 0, 4);
        }

        // UTF-8 BOM（保留BOM以便写回时不变）
        if (bom[0] == 0xEF && bom[1] == 0xBB && bom[2] == 0xBF)
            return new UTF8Encoding(true);

        // UTF-16 LE BOM
        if (bom[0] == 0xFF && bom[1] == 0xFE)
            return Encoding.Unicode;

        // UTF-16 BE BOM
        if (bom[0] == 0xFE && bom[1] == 0xFF)
            return Encoding.BigEndianUnicode;

        // 默认 GB2312（中文设备数据常见）
        return Encoding.GetEncoding("GB2312");
    }
}
