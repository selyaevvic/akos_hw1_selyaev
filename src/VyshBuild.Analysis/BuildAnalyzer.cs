using System.IO.Compression;
using System.Text;
using System.Xml;
using VyshBuild.Contracts;

namespace VyshBuild.Analysis;

internal static class BuildAnalyzer
{
    private const int MaxEntries = 2500;
    private const long MaxExpandedBytes = 100 * 1024 * 1024;
    private const int MaxProjectBytes = 128 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static BuildReport Analyze(Submission submission, byte[] bytes, CancellationToken cancellationToken)
    {
        var checks = new List<BuildCheck>
        {
            new("Файл", bytes.Length > 0, bytes.Length > 0 ? $"Получено {bytes.Length} байт." : "Файл пуст.")
        };
        var extension = Path.GetExtension(submission.FileName).ToLowerInvariant();
        var supported = extension is ".zip" or ".cs";
        checks.Add(new("Формат", supported,
            supported ? $"Поддерживаемый формат {extension}." : "Поддерживаются только ZIP и отдельный файл C#."));

        if (supported && bytes.Length > 0)
        {
            if (extension == ".cs")
                checks.Add(CheckSource(bytes));
            else
                InspectZip(bytes, checks, cancellationToken);
        }

        return new BuildReport(submission.Id, submission.AssignmentId, DateTimeOffset.UtcNow, checks);
    }

    private static BuildCheck CheckSource(byte[] bytes)
    {
        try
        {
            var source = StrictUtf8.GetString(bytes).TrimStart('\uFEFF');
            var hasText = !source.Contains('\0') && !string.IsNullOrWhiteSpace(source);
            return new("Исходник C#", hasText,
                hasText ? "Файл содержит текст UTF-8." : "В файле нет текста программы или есть нулевые байты.");
        }
        catch (DecoderFallbackException)
        {
            return new("Исходник C#", false, "Файл должен быть текстом UTF-8.");
        }
    }

    private static void InspectZip(byte[] bytes, List<BuildCheck> checks, CancellationToken cancellationToken)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            if (archive.Entries.Count is 0 or > MaxEntries)
            {
                checks.Add(new("Архив ZIP", false, $"Допустимо от 1 до {MaxEntries} записей."));
                return;
            }

            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var projects = new List<(string Path, ZipArchiveEntry Entry)>();
            var sourceFiles = new List<string>();
            long expandedBytes = 0;
            foreach (var entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = entry.FullName.Replace('\\', '/');
                var parts = name.TrimEnd('/').Split('/');
                if (parts.Any(part => part.Length == 0 || part is "." or ".." || part.Contains(':')
                    || part.Any(char.IsControl)) || !names.Add(string.Join('/', parts)))
                {
                    checks.Add(new("Архив ZIP", false, "Обнаружен небезопасный или повторяющийся путь."));
                    return;
                }

                if (entry.Length < 0 || entry.Length > MaxExpandedBytes - expandedBytes)
                {
                    checks.Add(new("Архив ZIP", false, "Заявленный объём содержимого превышает 100 МиБ."));
                    return;
                }

                expandedBytes += entry.Length;
                if (name.EndsWith('/') || parts.Any(IsGeneratedDirectory))
                    continue;

                var extension = Path.GetExtension(name);
                if (extension.Equals(".csproj", StringComparison.OrdinalIgnoreCase))
                    projects.Add((name, entry));
                if (entry.Length > 0 && extension.Equals(".cs", StringComparison.OrdinalIgnoreCase))
                    sourceFiles.Add(name);
            }

            checks.Add(new("Архив ZIP", true, $"Прочитан список записей ZIP ({archive.Entries.Count})."));
            foreach (var (path, project) in projects)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var directory = path[..(path.LastIndexOf('/') + 1)];
                if (sourceFiles.Any(source => source.StartsWith(directory, StringComparison.OrdinalIgnoreCase))
                    && IsProjectXml(project))
                {
                    checks.Add(new("Структура C#-проекта", true, $"Найден {path} с исходниками в его каталоге."));
                    return;
                }
            }

            checks.Add(new("Структура C#-проекта", false,
                "Нужны корректный .csproj с корнем Project и непустой .cs в каталоге проекта или его подкаталоге."));
        }
        catch (Exception error) when (error is InvalidDataException or IOException or NotSupportedException)
        {
            checks.Add(new("Чтение ZIP", false, "Архив повреждён или использует неподдерживаемый способ сжатия."));
        }
    }

    private static bool IsGeneratedDirectory(string part) =>
        part.Equals("bin", StringComparison.OrdinalIgnoreCase)
        || part.Equals("obj", StringComparison.OrdinalIgnoreCase)
        || part.Equals(".git", StringComparison.OrdinalIgnoreCase);

    private static bool IsProjectXml(ZipArchiveEntry entry)
    {
        if (entry.Length is <= 0 or > MaxProjectBytes)
            return false;

        try
        {
            // Read only a bounded prefix even if the archive metadata claims a smaller size.
            using var content = entry.Open();
            var bytes = new byte[MaxProjectBytes + 1];
            var count = content.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            if (count > MaxProjectBytes)
                return false;

            using var xml = new MemoryStream(bytes, 0, count, writable: false);
            using var reader = XmlReader.Create(xml, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxProjectBytes
            });
            if (reader.MoveToContent() != XmlNodeType.Element || reader.LocalName != "Project")
                return false;

            while (reader.Read()) { }
            return true;
        }
        catch (Exception error) when (error is XmlException or InvalidDataException or IOException or NotSupportedException)
        {
            return false;
        }
    }
}
