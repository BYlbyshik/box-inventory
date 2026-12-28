package inventory.boxes;

import org.json.JSONException;

import java.io.IOException;
import java.net.ConnectException;
import java.net.NoRouteToHostException;
import java.net.SocketTimeoutException;
import java.net.UnknownHostException;
import javax.net.ssl.SSLException;

/** Only app-owned text and status codes may reach the UI. Responses and URLs can contain secrets. */
final class DocSpaceIssue extends IOException {
    enum Step {
        SETTINGS("Чтение сохранённого ключа"), ROOT("Открытие «Моих документов»"),
        SEARCH("Поиск папки"), CREATE("Создание папки"), LIST("Чтение папки"),
        SAVE("Сохранение подключения"), LINK("Получение ссылки на файл"),
        DOWNLOAD("Скачивание файла"), UPLOAD("Загрузка файла на портал"),
        EXPORT("Подготовка ZIP"), RESTORE("Восстановление из ZIP"), LOCAL("Обновление базы на телефоне");

        final String label;
        Step(String label) { this.label = label; }
    }

    final Step step;
    final int status;
    final String title, detail, hint;

    private DocSpaceIssue(Step step, int status, String title, String source, String hint) {
        super(title);
        this.step = step;
        this.status = status;
        this.title = title;
        this.detail = step.label + "\n" + source + (status > 0 ? " · HTTP " + status : "");
        this.hint = hint;
    }

    boolean needsKey() {
        return step == Step.SETTINGS || (status == 401 && step != Step.DOWNLOAD);
    }

    static DocSpaceIssue describe(Step step, Exception failure) {
        return describe(step, failure, 0);
    }

    static DocSpaceIssue describe(Step step, Exception failure, int responseCode) {
        if (failure instanceof DocSpaceIssue) return (DocSpaceIssue) failure;
        if (failure instanceof DocSpacePath.Conflict) {
            step = Step.CREATE; // Re-reading the parent after a conflict has already changed the active step.
            if (failure.getCause() instanceof Exception) failure = (Exception) failure.getCause();
        }
        if (failure instanceof java.net.HttpRetryException)
            return http(step, ((java.net.HttpRetryException) failure).responseCode());
        if (failure instanceof CloudStorage.HttpError && ((CloudStorage.HttpError) failure).status > 0)
            return http(step, ((CloudStorage.HttpError) failure).status);
        if (failure instanceof DocSpacePath.Problem)
            return new DocSpaceIssue(step, responseCode, "Уточните папку", "Портал ответил", failure.getMessage());
        if (step == Step.SETTINGS)
            return local(step, "Не удалось прочитать ключ", "Подключите DocSpace заново на этом телефоне.");
        if (step == Step.SAVE)
            return local(step, "Настройки не сохранены", "Проверьте свободное место и разблокировку телефона.");
        if (step == Step.EXPORT)
            return local(step, "Не удалось создать ZIP", "Проверьте свободное место и доступность фотографий.");
        if (step == Step.LOCAL)
            return local(step, "База не обновлена", "Проверьте свободное место и целостность файлов базы. Повторите синхронизацию.");

        boolean file = step == Step.DOWNLOAD || step == Step.RESTORE;
        String server = file ? "Сервер файлов" : "Портал";
        if (failure instanceof UnknownHostException)
            return new DocSpaceIssue(step, 0, "Адрес не найден", server + " недоступен · DNS",
                    file ? "Проверьте сеть и повторите скачивание по новой ссылке."
                         : "Проверьте имя портала, интернет и VPN. Сервер не получил этот запрос.");
        if (failure instanceof SSLException)
            return new DocSpaceIssue(step, 0, "Ошибка защищённого соединения", server + " · TLS",
                    "Проверьте дату и время телефона. Попросите администратора проверить сертификат сервера.");
        if (failure instanceof SocketTimeoutException)
            return new DocSpaceIssue(step, 0, "Время ожидания истекло", server + " не ответил вовремя",
                    "Проверьте сеть и повторите запрос. Если ошибка повторится, уточните у администратора, доступен ли сервер.");
        if (failure instanceof ConnectException || failure instanceof NoRouteToHostException)
            return new DocSpaceIssue(step, 0, "Нет соединения", server + " недоступен",
                    "Проверьте подключение к сети, адрес и порт сервера. Для внутренней сети может понадобиться VPN.");
        if (step == Step.RESTORE)
            return local(step, "Не удалось открыть архив", "Проверьте ID резервной копии, целостность ZIP и свободное место.");
        if (file && failure instanceof IllegalArgumentException)
            return new DocSpaceIssue(step, responseCode, "Файл недоступен", server + " ответил",
                    "Ссылка не подходит для скачивания или ведёт на страницу входа. Повторите запрос и проверьте доступ к файлу.");
        if (failure instanceof JSONException || failure instanceof IllegalArgumentException)
            return new DocSpaceIssue(step, responseCode, "Неожиданный ответ", server + " ответил",
                    "Проверьте адрес портала и доступ к API DocSpace. Вместо данных сервер мог вернуть страницу входа.");
        return new DocSpaceIssue(step, 0, "Запрос не завершён", server + " · нет полного ответа",
                "Проверьте сеть и повторите запрос. Если ошибка повторится, сообщите администратору этап сбоя.");
    }

    private static DocSpaceIssue local(Step step, String title, String hint) {
        return new DocSpaceIssue(step, 0, title, "Ошибка на телефоне", hint);
    }

    private static DocSpaceIssue http(Step step, int code) {
        boolean download = step == Step.DOWNLOAD;
        String reply = download ? "Сервер файлов ответил" : "Портал ответил";
        if (download && (code == 401 || code == 403 || code == 404 || code == 410))
            return new DocSpaceIssue(step, code, "Ссылка на файл недоступна", reply,
                    "Повторите скачивание, чтобы получить новую ссылку. Проверьте, остался ли файл в DocSpace.");
        if (code == 401)
            return new DocSpaceIssue(step, code, "Портал не принял API-ключ", reply,
                    "Вставьте ключ целиком. Проверьте, что он создан на этом портале, действует и не отозван.");
        if (code == 403) {
            String operation = step == Step.CREATE ? "создание папки" : step == Step.UPLOAD ? "загрузку файла"
                    : step == Step.LINK ? "скачивание файла" : "чтение папки";
            boolean write = step == Step.CREATE || step == Step.UPLOAD;
            return new DocSpaceIssue(step, code, "Нет прав на " + operation, reply, write
                    ? "Проверьте право записи для файлов и папок у ключа и право добавлять данные в эту папку."
                    : "Проверьте права ключа на чтение файлов и папок, а также доступ пользователя к этому разделу.");
        }
        if (code == 404) {
            if (step == Step.ROOT)
                return new DocSpaceIssue(step, code, "Раздел «Мои документы» недоступен", reply,
                        "Проверьте адрес портала. Если у вас гостевой доступ, укажите ID доступной папки в комнате.");
            if (step == Step.LINK)
                return new DocSpaceIssue(step, code, "Файл не найден", reply,
                        "Проверьте ID файла и доступ к нему. Возможно, файл удалён.");
            return new DocSpaceIssue(step, code, "Папка не найдена", reply,
                    "Проверьте адрес портала и ID папки. Убедитесь, что папка доступна на этом портале.");
        }
        if (code == 408 || code == 504)
            return new DocSpaceIssue(step, code, "Сервер не успел выполнить запрос", reply,
                    "Повторите запрос позже. Если ошибка повторится, сообщите администратору код ответа.");
        if (code == 429)
            return new DocSpaceIssue(step, code, "Слишком много запросов", reply, "Подождите несколько минут и повторите запрос.");
        if (code == 413)
            return new DocSpaceIssue(step, code, "Файл слишком большой", reply,
                    "Уточните у администратора ограничение на размер загружаемых файлов.");
        if (code == 507)
            return new DocSpaceIssue(step, code, "В хранилище нет места", reply, "Проверьте квоту хранилища DocSpace.");
        if (code >= 500)
            return new DocSpaceIssue(step, code, "Ошибка на сервере", reply,
                    "Повторите позже. Если ошибка останется, передайте администратору этап и код ответа.");
        if (code >= 300 && code < 400)
            return new DocSpaceIssue(step, code, "Сервер перенаправил запрос", reply,
                    download ? "Повторите скачивание по новой ссылке." : "Укажите конечный HTTPS-адрес портала без страницы входа.");
        if (step == Step.CREATE && (code == 400 || code == 409))
            return new DocSpaceIssue(step, code, "Папка не создана", reply,
                    "Проверьте название папки или укажите ID существующей папки.");
        return new DocSpaceIssue(step, code, "Сервер отклонил запрос", reply,
                "Проверьте параметры запроса. Передайте администратору этап и код ответа.");
    }
}
