package inventory.boxes;

/** A display-only comparison is deliberately separated from the shareable report. */
final class DocSpaceReport {
    final String title, detail, hint, comparison;
    final boolean success;
    final String time = java.time.OffsetDateTime.now().format(
            java.time.format.DateTimeFormatter.ofPattern("dd.MM.yyyy HH:mm:ss xxx", java.util.Locale.ROOT));

    DocSpaceReport(String title, String detail, String hint, String comparison, boolean success) {
        this.title = title;
        this.detail = detail;
        this.hint = hint;
        this.comparison = comparison;
        this.success = success;
    }

    String report(String version, int sdk, String network) {
        return "Коробки " + version + " · Android API " + sdk + "\n" + time + "\nDocSpace · " + detail
                + "\nСеть сейчас · " + network + "\n" + title + "\n" + hint;
    }
}
