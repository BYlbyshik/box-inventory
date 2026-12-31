using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.Json;

namespace BoxInventory.Windows;

internal enum PortalStep { Input, Documents, Search, Folder, Create, List, Link, Download, Upload, Save, Local }
internal enum PortalField { None, Portal, Key, Folder }

// A trace lives for one folder check, listing or file transfer. Only fixed labels and numeric IDs survive.
internal sealed class PortalTrace
{
    internal int? Folder { get; private set; }
    internal int? FileId { get; set; }
    internal HttpStatusCode? PreviousStatus { get; set; }
    internal bool External { get; set; }
    internal bool WithPortalKey { get; set; }
    internal int Redirects { get; set; }
    internal PortalStep? LastSuccess { get; set; }
    internal HttpStatusCode? Status { get; private set; }
    internal string? Format { get; private set; }
    internal string Reply => (Status == null ? "" : $"   ·   HTTP {(int)Status}") + (Format == null ? "" : "   ·   " + Format);
    internal bool RateLimited { get; private set; }
    internal bool Challenge { get; private set; }
    internal bool WaitRequested { get; private set; }
    internal bool CanRenew => Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.Gone
        && !RateLimited && !Challenge && !WaitRequested && Format != "HTML";
    internal int RetrySeconds { get; private set; }
    internal string RetryHint => RetrySeconds switch
    {
        0 => "Подождите несколько минут и повторите проверку.",
        < 60 => $"Повторите через {RetrySeconds} с.",
        _ => $"Повторите через {(RetrySeconds + 59) / 60} мин."
    };

    internal void Begin(string? folder)
    {
        Folder = int.TryParse(folder, out var id) && id > 0 ? id : null;
        Status = null;
        Format = null;
        External = WithPortalKey = RateLimited = Challenge = WaitRequested = false;
        Redirects = 0;
        RetrySeconds = 0;
    }

    internal async Task Observe(HttpResponseMessage response, CancellationToken stop)
    {
        bool Header(string name, string expected) => response.Headers.TryGetValues(name, out var values)
            && values.Any(v => v.Trim().Equals(expected, StringComparison.OrdinalIgnoreCase));
        Status = response.StatusCode;
        var media = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant();
        Format = media switch
        {
            "text/html" or "application/xhtml+xml" => "HTML",
            "application/json" or "text/json" => "JSON",
            _ when media?.EndsWith("+json", StringComparison.Ordinal) == true => "JSON",
            "text/plain" => "Текст",
            null => null,
            _ => "Другой формат"
        };
        if (Status is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.Gone
            or HttpStatusCode.TooManyRequests)) return;
        WaitRequested = response.Headers.Contains("Retry-After");
        var retry = response.Headers.RetryAfter;
        var delay = retry?.Delta ?? retry?.Date - DateTimeOffset.UtcNow;
        if (delay?.TotalSeconds is > 0 and <= 86400) RetrySeconds = (int)Math.Ceiling(delay.Value.TotalSeconds);
        RateLimited = Header("X-RateLimit-Remaining", "0") || Header("RateLimit-Remaining", "0");
        Challenge = Header("cf-mitigated", "challenge");
        if (Status == HttpStatusCode.TooManyRequests || RateLimited || Challenge || response.Content.Headers.ContentLength == 0) return;

        // Some proxies omit or mislabel the media type. Inspect a short prefix only, never keep or display it.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(TimeSpan.FromSeconds(1));
        try
        {
            using var input = await response.Content.ReadAsStreamAsync(deadline.Token);
            var buffer = new byte[512];
            int count = await input.ReadAsync(buffer, deadline.Token);
            var prefix = System.Text.Encoding.UTF8.GetString(buffer, 0, count).TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
            if (prefix.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase)
                || prefix.StartsWith("<html", StringComparison.OrdinalIgnoreCase)
                || prefix.StartsWith("<head", StringComparison.OrdinalIgnoreCase)
                || prefix.StartsWith("<body", StringComparison.OrdinalIgnoreCase)) Format = "HTML";
            else if (prefix.StartsWith('{') || prefix.StartsWith('[')) Format = "JSON";
        }
        catch (Exception e) when (!stop.IsCancellationRequested && e is IOException or HttpRequestException or OperationCanceledException)
        {
            // Keep the original HTTP refusal even if its optional body is incomplete.
        }
    }

    internal string SuccessReport(bool found) => PortalIssue.ReportText(
        DateTimeOffset.Now, LastSuccess ?? PortalStep.Input, Status, Format, Folder, LastSuccess,
        found ? "Папка доступна для чтения" : "Путь найден не полностью",
        "Проверка без изменений. Право записи не проверялось.");
}

// Keep server bodies, signed URLs and exception messages out of UI, including tooltips.
internal sealed class PortalIssue(PortalStep step, string title, string hint,
    PortalField field = PortalField.None, HttpStatusCode? status = null) : Exception($"{title}. {hint}")
{
    internal PortalStep Step => step;
    internal string Title => title;
    internal string Hint => hint;
    internal PortalField Field => field;
    internal HttpStatusCode? Status { get; private set; } = status;
    internal string? Format { get; private set; }
    internal int? Folder { get; private set; }
    internal int? FileId { get; private set; }
    private string? _fileDetails;
    internal PortalStep? LastSuccess { get; private set; }
    internal string Stage => Label(step) + (FileId != null ? $"   ·   ID {FileId}" : Folder == null ? "" : $"   ·   ID {Folder}")
        + (Status == null ? "" : $"   ·   HTTP {(int)Status}") + (Format == null ? "" : "   ·   " + Format);
    private readonly DateTimeOffset _occurred = DateTimeOffset.Now;
    internal string Report => ReportText(_occurred, step, Status, Format, Folder, LastSuccess, title, hint, _fileDetails);
    internal string Progress => LastSuccess == null ? "" : $"Успешно · {Label(LastSuccess.Value)}";

    internal PortalIssue With(PortalTrace trace)
    {
        Status ??= trace.Status;
        Format = trace.Format;
        Folder = trace.Folder;
        FileId = trace.FileId;
        if (FileId != null)
        {
            _fileDetails = $"Файл · ID {FileId}";
            if (step == PortalStep.Download)
            {
                _fileDetails += Environment.NewLine + (trace.External ? "Другой сервер" : "Сервер портала");
                _fileDetails += trace.WithPortalKey ? " · С ключом портала" : " · По временной ссылке";
                if (trace.Redirects > 0) _fileDetails += $" · Переходов {trace.Redirects}";
            }
            if (trace.PreviousStatus is { } refused)
                _fileDetails += Environment.NewLine + $"Повтор после HTTP {(int)refused}";
        }
        LastSuccess = trace.LastSuccess;
        return this;
    }

    internal static string ReportText(DateTimeOffset occurred, PortalStep step, HttpStatusCode? status, string? format,
        int? folder, PortalStep? previous, string title, string hint, string? fileDetails = null)
    {
        var lines = new List<string> { $"Коробки {AppUpdates.Installed} · Windows",
            occurred.ToString("dd.MM.yyyy HH:mm:ss zzz", System.Globalization.CultureInfo.InvariantCulture), $"DocSpace · {Label(step)}" };
        if (folder != null) lines.Add((step is PortalStep.Search or PortalStep.Create ? "Родительская папка" : "Папка") + $" · ID {folder}");
        if (fileDetails != null) lines.Add(fileDetails);
        if (previous != null) lines.Add($"Успешно · {Label(previous.Value)}");
        if (status != null) lines.Add($"HTTP {(int)status}" + (format == null ? "" : " · " + format));
        lines.Add(title);
        lines.Add(hint);
        return string.Join(Environment.NewLine, lines);
    }

    internal static string Label(PortalStep step) => step switch
    {
        PortalStep.Input => "Проверка полей",
        PortalStep.Documents => "Доступ к «Моим документам»",
        PortalStep.Search => "Поиск подпапки",
        PortalStep.Folder => "Доступ к папке",
        PortalStep.Create => "Создание папки",
        PortalStep.List => "Список файлов",
        PortalStep.Link => "Запрос ссылки на файл",
        PortalStep.Download => "Скачивание файла",
        PortalStep.Upload => "Запись об удалении коробки",
        PortalStep.Save => "Сохранение подключения",
        _ => "Локальная копия"
    };

    internal static PortalIssue Http(PortalStep step, HttpStatusCode status, PortalTrace? trace = null)
    {
        PortalIssue Problem(string title, string hint, PortalField field = PortalField.None) =>
            new(step, title, hint, field, status);
        return (int)status switch
        {
            >= 300 and < 400 => Problem("Сервер перенаправил запрос",
                "Укажите конечный HTTPS-адрес портала. Проверьте настройки прокси и входа в сеть.", PortalField.Portal),
            401 or 403 or 410 when trace?.RateLimited == true => Problem("Лимит запросов исчерпан", trace.RetryHint),
            401 or 403 or 410 when trace?.Challenge == true => Problem("Сервер требует проверку в браузере",
                "Сравните сеть и VPN на двух устройствах. Попросите администратора проверить правила защиты сервера."),
            401 or 403 or 410 when trace?.Format == "HTML" && step == PortalStep.Download => Problem("Вместо файла пришла веб-страница",
                "DocSpace выдал ссылку. Проверьте сеть и фильтры сервера файлов по ID файла и времени сбоя."),
            403 when trace?.Format == "HTML" => Problem("Сервер вернул веб-страницу с отказом",
                "Сравните сеть и VPN на устройствах. Проверьте адрес портала и правила прокси. Права ключа не подтверждены."),
            401 or 403 or 410 when trace?.WaitRequested == true => Problem("Сервер просит повторить позже", trace.RetryHint),
            401 or 403 or 410 when step == PortalStep.Download => Problem(
                trace?.PreviousStatus == null ? "Сервер отклонил ссылку на файл" : "Сервер отклонил и новую ссылку",
                "DocSpace выдал ссылку. Передайте администратору ID файла и время сбоя для проверки доступа и журнала сервера."),
            401 => Problem("Сервер не принял API-ключ",
                "Проверьте, что ключ создан на этом портале и ещё действует. Вставьте ключ целиком.", PortalField.Key),
            403 when step == PortalStep.Upload => Problem("Сервер отклонил запись об удалении",
                "Проверьте права API-ключа на запись в эту папку. Для удаления коробки нужно разрешение на добавление файлов.", PortalField.Folder),
            403 when trace?.Format != "JSON" => Problem("Запрос отклонён без пояснения причины",
                "Сравните метку ключа и ID папки. Повторите проверку на обоих устройствах в одной сети."),
            403 when step == PortalStep.Create => Problem("Отказ при попытке создания папки",
                "Разрешите ключу запись в родительскую папку или укажите уже созданную папку.", PortalField.Folder),
            403 when step == PortalStep.Documents => Problem("Нет доступа к «Моим документам»",
                "Укажите ID папки с другого устройства вместо пути. Проверьте права API-ключа на чтение и настройки сети.", PortalField.Key),
            403 when step == PortalStep.Link => Problem("Сервер запретил скачивание файла",
                "Попросите владельца разрешить скачивание файлов и проверьте права API-ключа.", PortalField.Key),
            403 when step == PortalStep.Search => Problem("Сервер не открыл список подпапок",
                "Укажите ID конечной папки с другого устройства вместо пути. Проверьте права на чтение родительской папки.", PortalField.Folder),
            403 => Problem("Сервер запретил чтение папки",
                "Сравните ID папки и метку ключа на устройствах. Проверьте права на чтение папки и настройки сети.", PortalField.Folder),
            404 when step == PortalStep.Documents => Problem("Раздел «Мои документы» недоступен",
                "Проверьте адрес портала. Если у вас гостевой доступ, укажите ID доступной папки в комнате.", PortalField.Folder),
            404 when step is PortalStep.Link or PortalStep.Download => Problem("Файл больше не доступен",
                "Обновите каталог. Если ошибка повторится, проверьте наличие файла и права на скачивание."),
            404 => Problem("Папка не найдена",
                "Проверьте ID папки, доступ к ней и адрес портала DocSpace.", PortalField.Folder),
            408 or 504 => Problem("Сервер не успел выполнить запрос",
                "Подождите немного и повторите попытку. Если ошибка повторяется, проверьте доступность портала."),
            429 => Problem("Слишком много запросов", trace?.RetryHint ?? "Подождите несколько минут и повторите попытку."),
            >= 500 => Problem("Ошибка на стороне сервера",
                "Сервер ответил с ошибкой. Повторите попытку позже или сообщите администратору код HTTP."),
            400 or 409 when step == PortalStep.Create => Problem("Сервер не создал папку",
                "Проверьте название и путь. Если папка уже существует, укажите её ID.", PortalField.Folder),
            400 or 409 when step == PortalStep.Upload => Problem("DocSpace не принял запись об удалении",
                "Обновите каталог. Если коробка осталась, проверьте, разрешено ли добавлять файлы .bin в эту папку.", PortalField.Folder),
            _ => Problem("Сервер отклонил запрос",
                "Проверьте адрес портала и доступ к API DocSpace. Сообщите администратору код HTTP.")
        };
    }

    internal static PortalIssue From(Exception error, PortalStep step, HttpStatusCode? status = null)
    {
        if (error is PortalIssue issue) return issue;
        if (step == PortalStep.Save)
            return new(step, "Не удалось сохранить подключение",
                "Проверьте свободное место и права на запись в профиле Windows. Повторите подключение.");
        if (step == PortalStep.Local)
            return error is JsonException or InvalidDataException or FormatException or KeyNotFoundException or InvalidOperationException
                ? new(step, "Не удалось прочитать данные базы",
                    "Проверьте целостность файлов базы и обновите приложение на всех устройствах.")
                : new(step, "Не удалось открыть локальную копию",
                    "Проверьте свободное место и права на запись в профиле Windows.");
        if (error is HttpRequestException { StatusCode: { } code }) return Http(step, code);
        var kind = (error as HttpRequestException)?.HttpRequestError;
        var cause = error.GetBaseException();
        if (error is OperationCanceledException or TimeoutException || cause is TimeoutException or SocketException { SocketErrorCode: SocketError.TimedOut })
            return new(step, "Истекло время ожидания", "Проверьте сеть и доступность сервера. Повторите попытку.", status: status);
        if (kind == HttpRequestError.NameResolutionError || cause is SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.TryAgain or SocketError.NoData })
            return new(step, "Не удалось найти сервер по имени",
                "Проверьте адрес, подключение к сети, DNS и VPN.", step == PortalStep.Download ? PortalField.None : PortalField.Portal);
        if (kind == HttpRequestError.SecureConnectionError || cause is AuthenticationException)
            return new(step, "Не удалось установить соединение TLS",
                "Проверьте дату и время на ПК. Попросите администратора проверить сертификат сервера.");
        if (error is HttpRequestException or SocketException or IOException)
            return new(step, "Нет связи с сервером",
                "Проверьте сеть, доступность сервера и настройки VPN или прокси. Повторите попытку.", status: status);
        if (step is PortalStep.Download or PortalStep.Link)
            return new(step, "Некорректный ответ при скачивании",
                "Обновите каталог. Проверьте доступ к файлу и настройку HTTPS на сервере.", status: status);
        if (step == PortalStep.Upload)
            return new(step, "DocSpace не подтвердил запись об удалении",
                "Обновите каталог и проверьте, осталась ли коробка, прежде чем повторить удаление.", status: status);
        return new(step, "Ответ не похож на данные DocSpace",
            "Сервер ответил. Проверьте адрес портала и доступ к API. Вместо данных могла открыться страница входа.",
            PortalField.Portal, status);
    }
}
