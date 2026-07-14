using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace ModbusTool.Infrastructure.Logging;

public sealed class AppLogger
{
    private readonly string _logDirectory;
    private readonly TimeProvider _timeProvider;
    private readonly List<ImportantLogRow> _importantRows = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateOnly? _loadedImportantDate;

    public AppLogger(string path, string? importantExcelPath = null)
    {
        _logDirectory = Path.GetDirectoryName(path) ?? "";
        _timeProvider = TimeProvider.System;
    }

    public AppLogger(string logDirectory, TimeProvider timeProvider)
    {
        _logDirectory = logDirectory;
        _timeProvider = timeProvider;
    }

    public async Task WriteAsync(string message, CancellationToken cancellationToken)
    {
        await WriteAsync(_timeProvider.GetLocalNow(), message, cancellationToken);
    }

    public async Task WriteAsync(DateTimeOffset timestamp, string message, CancellationToken cancellationToken)
    {
        try
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
            if (!string.IsNullOrWhiteSpace(_logDirectory))
            {
                Directory.CreateDirectory(_logDirectory);
            }

            var line = $"{timestamp:yyyy-MM-dd HH:mm:ss.fff},{message}{Environment.NewLine}";
            await File.AppendAllTextAsync(OperationsPath(timestamp), line, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), cancellationToken);
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 日志属于诊断能力，写入失败不能中断设备控制、轮询或自动化。
        }
    }

    public async Task WriteExceptionAsync(string context, Exception exception, CancellationToken cancellationToken)
    {
        await WriteAsync($"异常|上下文={context}|类型={exception.GetType().FullName}|信息={exception.Message}{Environment.NewLine}{exception}", cancellationToken);
    }

    public void WriteFatalException(string context, Exception exception)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(_logDirectory))
            {
                Directory.CreateDirectory(_logDirectory);
            }

            var now = _timeProvider.GetLocalNow();
            File.AppendAllText(
                OperationsPath(now),
                $"{now:yyyy-MM-dd HH:mm:ss.fff},致命异常|上下文={context}|类型={exception.GetType().FullName}|信息={exception.Message}{Environment.NewLine}{exception}{Environment.NewLine}",
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        }
        catch
        {
        }
    }

    public async Task WriteImportantAsync(
        DateTimeOffset timestamp,
        int deviceId,
        string ipAddress,
        string message,
        string displayText,
        CancellationToken cancellationToken)
    {
        await WriteAsync(displayText, cancellationToken);

        try
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                EnsureImportantRowsLoaded(DateOnly.FromDateTime(timestamp.LocalDateTime));
                _importantRows.Add(new ImportantLogRow(timestamp, deviceId, ipAddress, message));
                WriteImportantWorkbook(DateOnly.FromDateTime(timestamp.LocalDateTime));
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 重要日志 Excel 被占用或写盘失败时，不能影响主业务。
        }
    }

    private void EnsureImportantRowsLoaded(DateOnly date)
    {
        if (_loadedImportantDate == date)
        {
            return;
        }

        _importantRows.Clear();
        _importantRows.AddRange(ReadImportantRows(ImportantExcelPath(date)));
        _loadedImportantDate = date;
    }

    private void WriteImportantWorkbook(DateOnly date)
    {
        if (!string.IsNullOrWhiteSpace(_logDirectory))
        {
            Directory.CreateDirectory(_logDirectory);
        }

        using var file = new FileStream(ImportantExcelPath(date), FileMode.Create, FileAccess.Write, FileShare.Read);
        using var archive = new ZipArchive(file, ZipArchiveMode.Create);
        WriteEntry(archive, "[Content_Types].xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>
              <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
              <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
            </Types>
            """);
        WriteEntry(archive, "_rels/.rels", """
            <?xml version="1.0" encoding="UTF-8"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
            </Relationships>
            """);
        WriteEntry(archive, "xl/_rels/workbook.xml.rels", """
            <?xml version="1.0" encoding="UTF-8"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
            </Relationships>
            """);
        WriteEntry(archive, "xl/workbook.xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
              <sheets>
                <sheet name="重要日志" sheetId="1" r:id="rId1"/>
              </sheets>
            </workbook>
            """);
        WriteEntry(archive, "xl/worksheets/sheet1.xml", BuildSheetXml());
    }

    private IReadOnlyList<ImportantLogRow> ReadImportantRows(string path)
    {
        if (!File.Exists(path))
        {
            return Array.Empty<ImportantLogRow>();
        }

        try
        {
            using var archive = ZipFile.OpenRead(path);
            var worksheet = archive.GetEntry("xl/worksheets/sheet1.xml");
            if (worksheet is null)
            {
                return Array.Empty<ImportantLogRow>();
            }

            using var stream = worksheet.Open();
            var document = XDocument.Load(stream);
            XNamespace spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            return document
                .Descendants(spreadsheet + "row")
                .Skip(1)
                .Select(row => row.Elements(spreadsheet + "c")
                    .Select(cell => cell.Descendants(spreadsheet + "t").FirstOrDefault()?.Value ?? "")
                    .ToArray())
                .Where(values => values.Length >= 4)
                .Select(values => new ImportantLogRow(
                    DateTimeOffset.TryParse(values[0], out var timestamp) ? timestamp : _timeProvider.GetLocalNow(),
                    int.TryParse(values[1], out var deviceId) ? deviceId : 0,
                    values[2],
                    values[3]))
                .ToArray();
        }
        catch
        {
            return Array.Empty<ImportantLogRow>();
        }
    }

    private string BuildSheetXml()
    {
        var builder = new StringBuilder();
        builder.AppendLine("""<?xml version="1.0" encoding="UTF-8"?>""");
        builder.AppendLine("""<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>""");
        AppendRow(builder, 1, "日期时间", "设备ID", "IP", "信息");

        for (var index = 0; index < _importantRows.Count; index++)
        {
            var row = _importantRows[index];
            AppendRow(
                builder,
                index + 2,
                row.Timestamp.ToString("yyyy-MM-dd HH:mm:ss"),
                row.DeviceId.ToString("00"),
                row.IpAddress,
                row.Message);
        }

        builder.AppendLine("</sheetData></worksheet>");
        return builder.ToString();
    }

    private static void AppendRow(StringBuilder builder, int rowIndex, params string[] values)
    {
        builder.Append($"""<row r="{rowIndex}">""");
        for (var index = 0; index < values.Length; index++)
        {
            builder.Append($"""<c r="{ColumnName(index + 1)}{rowIndex}" t="inlineStr"><is><t>{EscapeXml(values[index])}</t></is></c>""");
        }

        builder.AppendLine("</row>");
    }

    private static void WriteEntry(ZipArchive archive, string name, string content)
    {
        var entry = archive.CreateEntry(name);
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(content);
    }

    private static string ColumnName(int index)
    {
        var name = "";
        while (index > 0)
        {
            index--;
            name = (char)('A' + index % 26) + name;
            index /= 26;
        }

        return name;
    }

    private static string EscapeXml(string value)
    {
        return value
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal)
            .Replace("'", "&apos;", StringComparison.Ordinal);
    }

    private string OperationsPath(DateTimeOffset timestamp)
    {
        return Path.Combine(_logDirectory, $"operations-{timestamp:yyyy-MM-dd}.csv");
    }

    private string ImportantExcelPath(DateOnly date)
    {
        return Path.Combine(_logDirectory, $"important-logs-{date:yyyy-MM-dd}.xlsx");
    }

    private sealed record ImportantLogRow(DateTimeOffset Timestamp, int DeviceId, string IpAddress, string Message);
}
