package inventory.boxes;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.Intent;
import android.content.res.ColorStateList;
import android.net.Uri;
import android.text.format.Formatter;
import android.view.Gravity;
import android.view.View;
import android.widget.Button;
import android.widget.FrameLayout;
import android.widget.ImageButton;
import android.widget.LinearLayout;
import android.widget.ProgressBar;
import android.widget.Switch;
import android.widget.TextView;
import android.widget.Toast;

/** Only the update card and the settings badge change during a check or transfer. */
final class AppUpdates {
    private static final int INSTALL_ACCESS = 31;
    private static final String VERSION = BuildConfig.VERSION_NAME;
    private final Activity activity;
    private final InventoryViews ui;
    private final UpdateSession session;
    private ImageButton gear;
    private View dot;
    private TextView status;
    private Button update, check, report;
    private ProgressBar bar;
    private boolean returning;

    AppUpdates(Activity activity, InventoryViews ui) {
        this.activity = activity;
        this.ui = ui;
        session = UpdateSession.get(activity);
    }

    void resume() {
        session.resume(this);
        if (!returning) return;
        returning = false;
        if (status == null || !session.available()) return;
        if (ApkUpdate.canInstall(activity)) session.start(false); // Verify again after returning from Settings.
        else session.installError("Установка не разрешена. Нажмите «Установить», чтобы открыть настройки Android.");
    }

    void pause() { session.pause(this); }

    boolean onResult(int request) {
        if (request != INSTALL_ACCESS) return false;
        returning = true;
        return true;
    }

    void clearViews() {
        gear = null;
        dot = null;
        status = null;
        bar = null;
        update = check = report = null;
    }

    FrameLayout settingsButton(Runnable open) {
        FrameLayout frame = new FrameLayout(activity);
        gear = ui.iconButton("Настройки", R.drawable.ic_settings, ui.ink, open);
        frame.addView(gear);
        dot = new View(activity);
        dot.setBackground(ui.shape(ui.accent, 5));
        FrameLayout.LayoutParams badge = new FrameLayout.LayoutParams(ui.dp(9), ui.dp(9), Gravity.TOP | Gravity.END);
        badge.topMargin = badge.rightMargin = ui.dp(6);
        frame.addView(dot, badge);
        refresh();
        return frame;
    }

    private Switch option(LinearLayout card, String label, boolean enabled) {
        Switch toggle = new Switch(activity);
        toggle.setText(label);
        toggle.setTextColor(ui.ink);
        toggle.setTextSize(16);
        toggle.setMinHeight(ui.dp(44));
        toggle.setSwitchPadding(ui.dp(10));
        toggle.setChecked(enabled);
        ui.add(card, toggle, 0);
        return toggle;
    }

    void addTo(LinearLayout body) {
        LinearLayout heading = ui.row();
        ui.equal(heading, ui.text("Обновления", 19, ui.ink, true), 0);
        heading.addView(ui.text("Версия " + VERSION, 14, ui.muted, false));
        ui.add(body, heading, 22);

        LinearLayout card = ui.column();
        ui.pad(card, 15, 13);
        card.setBackground(ui.shape(ui.surface, 18));
        Switch automatic = option(card, "Автопроверка на GitHub", session.autoCheck());
        ui.add(card, ui.text("При запуске, не чаще раза в сутки", 14, ui.muted, false), 0);
        Switch wifi = option(card, "Загружать по Wi-Fi", session.wifi());
        TextView wifiInfo = ui.text("В безлимитной сети. Установку подтвердите вы.", 14, ui.muted, false);
        ui.add(card, wifiInfo, 0);
        wifi.setVisibility(automatic.isChecked() ? View.VISIBLE : View.GONE);
        wifiInfo.setVisibility(wifi.getVisibility());
        automatic.setOnCheckedChangeListener((view, enabled) -> {
            wifi.setVisibility(enabled ? View.VISIBLE : View.GONE);
            wifiInfo.setVisibility(wifi.getVisibility());
            session.preferences(enabled, wifi.isChecked());
        });
        wifi.setOnCheckedChangeListener((view, enabled) -> session.preferences(automatic.isChecked(), enabled));

        status = ui.text("", 15, ui.muted, true);
        status.setGravity(Gravity.CENTER_VERTICAL);
        status.setMinLines(2);
        ui.add(card, status, 9);
        bar = new ProgressBar(activity, null, android.R.attr.progressBarStyleHorizontal);
        bar.setProgressTintList(ColorStateList.valueOf(ui.accent));
        bar.setProgressBackgroundTintList(ColorStateList.valueOf(ui.soft));
        bar.setMax(100);
        ui.add(card, bar, 0);
        update = ui.button("Обновить", true, () -> {
            if (session.loading) session.cancel();
            else session.start(false);
        });
        ui.add(card, update, 6);
        check = ui.button("Проверить обновления", false, session::check);
        ui.add(card, check, 7);
        report = ui.action("Скопировать отчёт", R.drawable.ic_copy, false, this::copyReport);
        ui.add(card, report, 7);
        Button history = ui.button("История версий ↗", false, this::history);
        history.setBackground(ui.touch(0, 12, 0));
        ui.add(card, history, 3);
        ui.add(body, card, 10);
        refresh();
    }

    void refresh() {
        boolean available = session.available();
        if (gear != null) {
            dot.setVisibility(available ? View.VISIBLE : View.INVISIBLE);
            String label = available ? "Настройки. Доступна версия " + session.latest.version : "Настройки";
            gear.setContentDescription(label);
            gear.setTooltipText(label);
        }
        if (status == null) return;
        boolean checking = session.checking;
        boolean loading = session.loading;
        boolean ready = !loading && session.ready();
        String error = session.issue;
        String message = session.latest == null ? "Проверьте наличие новой версии" : "Установлена актуальная версия";
        if (!error.isEmpty()) message = error;
        if (available) {
            message = (ready ? "Готова к установке " : "Доступна версия ") + session.latest.version
                    + "  ·  " + Formatter.formatShortFileSize(activity, session.latest.size);
            if (!error.isEmpty()) message += "\n" + error;
        }
        if (checking) message = "Проверяем GitHub…";
        if (loading) message = session.cancelling ? "Отменяем загрузку…"
                : session.progress >= 100 ? "Проверяем файл и подпись…"
                : "Загружаем " + session.latest.version + "   ·   " + session.progress + "%";
        status.setText(message);
        status.setTextColor(available && !checking ? ui.accent : ui.muted);
        bar.setVisibility(loading ? View.VISIBLE : View.GONE);
        if (loading) bar.setProgress(session.progress);
        update.setVisibility(available ? View.VISIBLE : View.GONE);
        update.setText(loading ? "Отменить загрузку" : ready ? "Установить" : "Обновить");
        update.setEnabled(!checking && !session.cancelling);
        check.setEnabled(!checking && !loading);
        check.setText(checking ? "Проверяем…" : "Проверить обновления");
        report.setVisibility(checking || loading || error.isEmpty() ? View.GONE : View.VISIBLE);
    }

    void install(GitHubRelease.Asset release) {
        if (status == null || activity.isFinishing() || activity.isDestroyed() || session.latest != release) return;
        if (!ApkUpdate.canInstall(activity)) {
            new AlertDialog.Builder(activity)
                    .setTitle("Разрешите установку обновлений")
                    .setMessage("В настройках Android разрешите установку из «Коробок» и вернитесь в приложение. "
                            + "Android попросит подтвердить обновление до версии " + release.version + ".")
                    .setNegativeButton("Позже", null)
                    .setPositiveButton("Открыть настройки", (dialog, button) -> {
                        try {
                            activity.startActivityForResult(ApkUpdate.permission(activity), INSTALL_ACCESS);
                        } catch (RuntimeException unavailable) {
                            session.installError("Откройте настройки Android и разрешите установку из «Коробок».");
                        }
                    }).show();
            return;
        }
        try {
            activity.startActivity(ApkUpdate.install(activity, release));
        } catch (RuntimeException unavailable) {
            session.installError("Не удалось открыть установщик Android. Проверьте разрешение на установку приложений.");
        }
    }

    private void copyReport() {
        if (session.issue.isEmpty() || session.checking || session.loading) return;
        String time = java.text.DateFormat.getDateTimeInstance().format(new java.util.Date(session.completed));
        String text = "Коробки · Android " + VERSION + "\n" + session.stage + " · GitHub · " + time + "\n" + session.issue;
        try {
            activity.getSystemService(ClipboardManager.class).setPrimaryClip(ClipData.newPlainText("Обновления GitHub", text));
            Toast.makeText(activity, "Отчёт скопирован", Toast.LENGTH_SHORT).show();
        } catch (RuntimeException unavailable) {
            Toast.makeText(activity, "Не удалось скопировать отчёт.", Toast.LENGTH_SHORT).show();
        }
    }

    private void history() {
        try {
            activity.startActivity(new Intent(Intent.ACTION_VIEW, Uri.parse(GitHubRelease.RELEASES))
                    .addCategory(Intent.CATEGORY_BROWSABLE));
        } catch (RuntimeException error) {
            Toast.makeText(activity, "Не удалось открыть историю версий.", Toast.LENGTH_LONG).show();
        }
    }
}
