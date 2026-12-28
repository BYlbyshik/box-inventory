using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.Json;

namespace BoxInventory.Windows;

internal enum PortalStep { Input, Documents, Folder, Create, List, Link, Download, Save, Local }
internal enum PortalField { None, Portal, Key, Folder }

// Keep server bodies, signed URLs and exception messages out of UI, including tooltips.
internal sealed class PortalIssue(PortalStep step, string title, string hint,
    PortalField field = PortalField.None, HttpStatusCode? status = null) : Exception($"{title}. {hint}")
{
    internal PortalStep Step => step;
    internal string Title => title;
    internal string Hint => hint;
    internal PortalField Field => field;
    internal HttpStatusCode? Status => status;
    internal string Stage => Label(step) + (status == null ? "" : $"   ·   HTTP {(int)status}");

    internal static string Label(PortalStep step) => step switch
    {
        PortalStep.Input => "Проверка полей",
        PortalStep.Documents => "Доступ к «Моим документам»",
        PortalStep.Folder => "Доступ к папке",
        PortalStep.Create => "Создание папки",
        PortalStep.List => "Список файлов",
        PortalStep.Link => "Запрос ссылки на файл",
        PortalStep.Download => "Скачивание файла",
        PortalStep.Save => "Сохранение подключения",
        _ => "Локальная копия"
    };

    internal static PortalIssue Http(PortalStep step, HttpStatusCode status)
    {
        PortalIssue Problem(string title, string hint, PortalField field = PortalField.None) =>
            new(step, title, hint, field, status);
        return (int)status switch
        {
            >= 300 and < 400 => Problem("Сервер перенаправил запрос",
                "Укажите конечный HTTPS-адрес портала. Проверьте настройки прокси и входа в сеть.", PortalField.Portal),
            401 or 403 when step == PortalStep.Download => Problem("Сервер отклонил ссылку на файл",
                "Срок ссылки мог истечь. Обновите каталог, чтобы получить новую ссылку."),
            401 => Problem("Сервер не принял API-ключ",
                "Проверьте, что ключ создан на этом портале и ещё действует. Вставьте ключ целиком.", PortalField.Key),
            403 when step == PortalStep.Create => Problem("Нет прав для создания папки",
                "Разрешите ключу запись в родительскую папку или укажите уже созданную папку.", PortalField.Folder),
            403 when step == PortalStep.Documents => Problem("Нет доступа к «Моим документам»",
                "Проверьте права API-ключа на чтение файлов или укажите ID доступной общей папки.", PortalField.Key),
            403 when step == PortalStep.Link => Problem("Нет прав на скачивание файла",
                "Попросите владельца разрешить скачивание файлов и проверьте права API-ключа.", PortalField.Key),
            403 => Problem("Сервер запретил чтение папки",
                "Проверьте доступ к этой папке и права API-ключа на чтение файлов.", PortalField.Folder),
            404 when step == PortalStep.Documents => Problem("Раздел «Мои документы» недоступен",
                "Проверьте адрес портала. Если у вас гостевой доступ, укажите ID доступной папки в комнате.", PortalField.Folder),
            404 when step is PortalStep.Link or PortalStep.Download => Problem("Файл больше не доступен",
                "Обновите каталог. Если ошибка повторится, проверьте наличие файла и права на скачивание."),
            404 => Problem("Папка не найдена",
                "Проверьте ID папки, доступ к ней и адрес портала DocSpace.", PortalField.Folder),
            408 or 504 => Problem("Сервер не успел выполнить запрос",
                "Подождите немного и повторите попытку. Если ошибка повторяется, проверьте доступность портала."),
            429 => Problem("Слишком много запросов", "Подождите несколько минут и повторите попытку."),
            >= 500 => Problem("Ошибка на стороне сервера",
                "Сервер ответил с ошибкой. Повторите попытку позже или сообщите администратору код HTTP."),
            400 or 409 when step == PortalStep.Create => Problem("Сервер не создал папку",
                "Проверьте название и путь. Если папка уже существует, укажите её ID.", PortalField.Folder),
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
        return new(step, "Ответ не похож на данные DocSpace",
            "Сервер ответил. Проверьте адрес портала и доступ к API. Вместо данных могла открыться страница входа.",
            PortalField.Portal, status);
    }
}
