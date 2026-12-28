package inventory.boxes;

import java.io.IOException;
import java.io.InputStream;
import java.net.HttpURLConnection;
import java.nio.charset.StandardCharsets;
import java.util.Locale;

import static inventory.boxes.DocSpaceIssue.Step;

/** Per-operation facts. Never keep raw response bodies, headers, addresses or credentials here. */
final class DocSpaceTrace {
    Step step;
    int code;
    String type = "";
    String folder = "";
    String passed = "";
    String file = "";
    int previousStatus, redirects;
    boolean external, portalAuth;
    boolean limit, challenge;
    int retrySeconds;

    void reset() {
        folder = passed = "";
        begin(Step.ROOT);
    }

    void begin(Step next) {
        step = next;
        if (next != Step.LINK && next != Step.DOWNLOAD) {
            file = "";
            previousStatus = 0;
        }
        redirects = 0;
        external = portalAuth = false;
        code = retrySeconds = 0;
        type = "";
        limit = challenge = false;
    }

    void folder(String id) { folder = DocSpacePath.numericId(id); }

    void response(HttpURLConnection request, int status) {
        code = status;
        String mime = request.getContentType();
        if (mime != null) {
            mime = mime.split(";", 2)[0].trim().toLowerCase(Locale.ROOT);
            if (mime.equals("text/html") || mime.equals("application/xhtml+xml")) type = "HTML";
            else if (mime.equals("application/json") || mime.equals("text/json") || mime.endsWith("+json")) type = "JSON";
            else if (mime.equals("text/plain")) type = "Текст";
        }
        if (code != 403 && code != 429 && code != 401 && code != 410) return;
        limit = code == 429 || "0".equals(request.getHeaderField("X-RateLimit-Remaining"))
                || "0".equals(request.getHeaderField("RateLimit-Remaining"));
        challenge = "challenge".equalsIgnoreCase(request.getHeaderField("cf-mitigated"));
        retrySeconds = retryDelay(request.getHeaderField("Retry-After"), java.time.Instant.now().getEpochSecond());
        // Some proxies omit or mislabel the content type. Sample at most 2 KiB and discard it.
        if (status != 429 && !challenge && !limit) {
            try (InputStream stream = request.getErrorStream()) {
                if (stream != null) {
                    byte[] sample = new byte[2048];
                    int length = stream.read(sample);
                    if (length > 0) detect(new String(sample, 0, length, StandardCharsets.UTF_8));
                }
            } catch (IOException | RuntimeException ignored) {
                // A missing or unreadable error page must not hide the HTTP status.
            }
        }
    }

    static int retryDelay(String value, long now) {
        if (value == null) return 0;
        String valid = value.trim();
        try {
            long delay = valid.matches("[0-9]{1,6}") ? Long.parseLong(valid)
                    : java.time.ZonedDateTime.parse(valid, java.time.format.DateTimeFormatter.RFC_1123_DATE_TIME)
                            .toEpochSecond() - now;
            return delay > 0 && delay <= 86400 ? (int) delay : 0;
        } catch (java.time.DateTimeException invalid) { return 0; }
    }

    void detect(String body) {
        String start = body.substring(0, Math.min(256, body.length())).replace("\uFEFF", "").trim()
                .toLowerCase(Locale.ROOT);
        if (start.startsWith("<html") || start.startsWith("<!doctype html") || start.startsWith("<head")
                || start.startsWith("<body")) type = "HTML";
        else if (start.startsWith("{") || start.startsWith("[")) type = "JSON";
    }

    String detail(String base) {
        StringBuilder text = new StringBuilder(base);
        if (!type.isEmpty()) text.append(" · ").append(type);
        if (!folder.isEmpty()) {
            text.append(step == Step.CREATE || step == Step.SEARCH ? "\nРодительская папка" : "\nПапка");
            text.append(" · ID ").append(folder);
        }
        if (!file.isEmpty()) text.append("\nФайл · ID ").append(file);
        if (step == Step.DOWNLOAD) {
            text.append(external ? "\nДругой сервер" : "\nСервер портала");
            text.append(portalAuth ? " · С ключом портала" : " · По временной ссылке");
            if (redirects > 0) text.append(" · Переходов ").append(redirects);
        }
        if (previousStatus > 0) text.append("\nПовтор после HTTP ").append(previousStatus);
        if (!passed.isEmpty()) text.append("\nУспешно · ").append(passed);
        return text.toString();
    }

    String retryHint() {
        if (retrySeconds == 0) return "Подождите несколько минут и повторите проверку.";
        if (retrySeconds < 60) return "Повторите через " + retrySeconds + " с.";
        return "Повторите через " + ((retrySeconds + 59) / 60) + " мин.";
    }
}
