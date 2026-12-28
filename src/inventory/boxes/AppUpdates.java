package inventory.boxes;

import android.app.Activity;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.net.Uri;
import android.view.Gravity;
import android.view.View;
import android.widget.Button;
import android.widget.FrameLayout;
import android.widget.ImageButton;
import android.widget.LinearLayout;
import android.widget.Switch;
import android.widget.TextView;
import android.widget.Toast;

import java.util.concurrent.TimeUnit;

/** Version checks never run on the inventory worker and never rebuild the current screen. */
final class AppUpdates {
    private static final String VERSION = BuildConfig.VERSION_NAME;
    private static final long DAY = TimeUnit.DAYS.toMillis(1);
    private final Activity activity;
    private final InventoryViews ui;
    private final SharedPreferences prefs;
    private final SharedPreferences.OnSharedPreferenceChangeListener changes = (store, key) -> refresh();
    private ImageButton gear;
    private View dot;
    private TextView status;
    private Button download, check, report;
    private static boolean checking; // Accessed only on the main thread, including after a theme change.

    AppUpdates(Activity activity, InventoryViews ui) {
        this.activity = activity;
        this.ui = ui;
        prefs = activity.getSharedPreferences("app-updates", Context.MODE_PRIVATE);
    }

    void resume() {
        prefs.registerOnSharedPreferenceChangeListener(changes);
        refresh();
        long age = System.currentTimeMillis() - prefs.getLong("attempt", 0);
        if (prefs.getBoolean("auto", true) && (age < 0 || age >= DAY)) check();
    }

    void pause() { prefs.unregisterOnSharedPreferenceChangeListener(changes); }

    void clearViews() {
        gear = null;
        dot = null;
        status = null;
        download = check = report = null;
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

    void addTo(LinearLayout body) {
        LinearLayout heading = ui.row();
        ui.equal(heading, ui.text("Обновления", 19, ui.ink, true), 0);
        heading.addView(ui.text("Версия " + VERSION, 14, ui.muted, false));
        ui.add(body, heading, 22);

        LinearLayout card = ui.column();
        ui.pad(card, 15, 13);
        card.setBackground(ui.shape(ui.surface, 18));
        Switch automatic = new Switch(activity);
        automatic.setText("Автопроверка на GitHub");
        automatic.setTextColor(ui.ink);
        automatic.setTextSize(16);
        automatic.setMinHeight(ui.dp(48));
        automatic.setSwitchPadding(ui.dp(10));
        automatic.setChecked(prefs.getBoolean("auto", true));
        automatic.setOnCheckedChangeListener((view, enabled) -> prefs.edit().putBoolean("auto", enabled).apply());
        ui.add(card, automatic, 0);
        ui.add(card, ui.text("При запуске, не чаще раза в сутки", 14, ui.muted, false), 0);

        status = ui.text("", 15, ui.muted, true);
        status.setGravity(Gravity.CENTER_VERTICAL);
        status.setMinLines(2);
        ui.add(card, status, 9);
        download = ui.action("Скачать APK с GitHub", R.drawable.ic_download, true, this::download);
        ui.add(card, download, 6);
        check = ui.button("Проверить обновления", false, this::check);
        ui.add(card, check, 7);
        report = ui.action("Скопировать отчёт", R.drawable.ic_copy, false, this::copyReport);
        ui.add(card, report, 7);
        Button history = ui.button("История версий ↗", false, () -> open(GitHubRelease.RELEASES));
        history.setBackground(ui.touch(0, 12, 0));
        ui.add(card, history, 3);
        ui.add(body, card, 10);
        refresh();
    }

    private void refresh() {
        String latest = prefs.getString("latest", "");
        boolean available = GitHubRelease.newer(latest, VERSION);
        if (gear != null) {
            dot.setVisibility(available ? View.VISIBLE : View.INVISIBLE);
            String label = available ? "Настройки. Доступна версия " + latest : "Настройки";
            gear.setContentDescription(label);
            gear.setTooltipText(label);
        }
        if (status == null) return;
        String error = prefs.getString("issue", "");
        report.setVisibility(checking || error.isEmpty() ? View.GONE : View.VISIBLE);
        String message = latest.isEmpty() ? "Проверьте наличие новой версии" : "Установлена актуальная версия";
        if (!error.isEmpty()) message = error;
        if (available) message = "Доступна версия " + latest + (error.isEmpty() ? "" : "\n" + error);
        status.setText(checking ? "Проверяем GitHub…" : message);
        status.setTextColor(available && !checking ? ui.accent : ui.muted);
        download.setVisibility(available ? View.VISIBLE : View.GONE);
        download.setEnabled(!checking);
        check.setEnabled(!checking);
        check.setText(checking ? "Проверяем…" : "Проверить обновления");
    }

    private void check() {
        if (checking) return;
        checking = true;
        prefs.edit().putLong("attempt", System.currentTimeMillis()).apply();
        refresh();
        new Thread(() -> {
            SharedPreferences.Editor result = prefs.edit();
            try {
                result.putString("latest", GitHubRelease.fetch()).remove("issue");
            } catch (GitHubRelease.Unavailable error) {
                result.putString("issue", error.getMessage());
            } catch (Exception error) {
                result.putString("issue", "Не удалось проверить GitHub. Проверьте сеть и повторите.");
            }
            activity.runOnUiThread(() -> {
                checking = false;
                // Notify the visible settings screen even when the version did not change.
                result.putLong("completed", System.currentTimeMillis()).apply();
            });
        }, "GitHub release check").start();
    }

    private void copyReport() {
        String issue = prefs.getString("issue", "");
        if (issue.isEmpty() || checking) return;
        String time = java.text.DateFormat.getDateTimeInstance().format(new java.util.Date(prefs.getLong("completed", 0)));
        String text = "Коробки · Android " + VERSION + "\nПроверка обновлений GitHub · " + time + "\n" + issue;
        try {
            activity.getSystemService(ClipboardManager.class).setPrimaryClip(ClipData.newPlainText("Обновления GitHub", text));
            Toast.makeText(activity, "Отчёт скопирован", Toast.LENGTH_SHORT).show();
        } catch (RuntimeException unavailable) {
            Toast.makeText(activity, "Не удалось скопировать отчёт.", Toast.LENGTH_SHORT).show();
        }
    }

    private void download() {
        String latest = prefs.getString("latest", "");
        if (GitHubRelease.newer(latest, VERSION)) open(GitHubRelease.download(latest));
    }

    private void open(String address) {
        try {
            activity.startActivity(new Intent(Intent.ACTION_VIEW, Uri.parse(address)).addCategory(Intent.CATEGORY_BROWSABLE));
        } catch (RuntimeException error) {
            Toast.makeText(activity, "Не удалось открыть ссылку GitHub в браузере.", Toast.LENGTH_LONG).show();
        }
    }
}
