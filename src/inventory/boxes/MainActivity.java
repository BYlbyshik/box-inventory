package inventory.boxes;

import android.content.res.Configuration;
import android.graphics.Color;
import android.view.inputmethod.EditorInfo;
import android.widget.Button;
import android.widget.FrameLayout;
import java.text.Collator;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.List;

import android.app.Activity;
import android.app.AlertDialog;
import android.app.Dialog;
import android.Manifest;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.pm.PackageManager;
import android.content.Intent;
import android.graphics.BitmapFactory;
import android.net.Uri;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.print.PrintAttributes;
import android.print.PrintManager;
import android.provider.MediaStore;
import android.text.Editable;
import android.text.InputType;
import android.text.TextWatcher;
import android.view.Gravity;
import android.view.View;
import android.view.WindowManager;
import android.view.inputmethod.InputMethodManager;
import android.widget.EditText;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;
import android.widget.Toast;

import java.io.File;
import java.io.FileInputStream;
import java.io.IOException;
import java.io.OutputStream;
import java.text.SimpleDateFormat;
import java.util.Date;
import java.util.Locale;
import java.util.concurrent.Callable;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.function.Consumer;

import com.google.android.gms.auth.api.identity.AuthorizationResult;
import com.google.android.gms.auth.api.identity.Identity;

public final class MainActivity extends Activity {
    private static final int SCAN = 1, PHOTO = 2, CAPTURE = 3, PDF = 4, SAVE_ZIP = 5, IMPORT = 6;
    private static final int GOOGLE_AUTH = 7;
    private static final ExecutorService IO = Executors.newSingleThreadExecutor();
    private final Locale russian = Locale.forLanguageTag("ru");
    private InventoryViews ui;
    private AppUpdates updates;
    private InventoryFiles files;
    private SyncController sync;
    private Inventory inventory;
    private String screen = "catalog", boxId, search = "", captureName, exportBoxId;
    private static final String[] SORTS = {"Сначала новые", "По названию", "По месту", "По количеству"};
    private String cloudParent = "catalog", backupParent = "cloud";
    private int theme, order, catalogY, detailY;
    private ScrollView scroll;
    private TextView resultTitle, boxCount, unitCount, detailName, detailPlace;
    private View sortBar;
    private LinearLayout root, body, bar, list, header;
    private Dialog boxDialog;
    private EditText itemName, itemQuantity;
    private Bundle itemDraft;
    private boolean busy;
    private boolean readingSync;
    private TextView syncStatus;
    private final Handler timer = new Handler(Looper.getMainLooper());
    private final Runnable syncListener = this::refreshScreen;
    private final Runnable poll = new Runnable() {
        @Override public void run() {
            sync.request();
            timer.postDelayed(this, 20_000);
        }
    };

    private int choice(String key, int count) {
        try {
            int value = getPreferences(MODE_PRIVATE).getInt(key, 0);
            return value >= 0 && value < count ? value : 0;
        } catch (ClassCastException oldSetting) { return 0; }
    }

    @Override public void onCreate(Bundle state) {
        theme = choice("theme", 3);
        order = choice("order", SORTS.length);
        boolean systemDark = (getResources().getConfiguration().uiMode & Configuration.UI_MODE_NIGHT_MASK)
                == Configuration.UI_MODE_NIGHT_YES;
        boolean dark = theme == 2 || (theme == 0 && systemDark);
        setTheme(dark ? R.style.AppThemeDark : R.style.AppTheme);
        super.onCreate(state);
        getWindow().setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE
                | WindowManager.LayoutParams.SOFT_INPUT_STATE_ALWAYS_HIDDEN);
        ui = new InventoryViews(this, dark);
        updates = new AppUpdates(this, ui);
        files = new InventoryFiles(getFilesDir());
        sync = SyncController.get(this);
        if (state != null) {
            screen = state.getString("screen", "catalog");
            cloudParent = state.getString("cloudParent", "catalog");
            backupParent = state.getString("backupParent", "cloud");
            catalogY = state.getInt("catalogY");
            detailY = state.getInt("detailY");
            boxId = state.getString("box");
            search = state.getString("search", "");
            itemDraft = state.getBundle("draft");
            captureName = state.getString("capture");
            exportBoxId = state.getString("exportBox");
        }
        try {
            inventory = sync.load();
            render();
        } catch (Exception unreadable) {
            inventory = null;
            screen = "catalog";
            layout("Коробки", null);
            ui.add(body, ui.text("Не удалось открыть журнал", 25, ui.ink, true), 18);
            ui.add(body, ui.text("Можно восстановить данные из резервной копии.", 16, ui.muted, false), 12);
            ui.add(body, ui.button("Восстановить из ZIP", true, this::pickBackup), 20);
        }
    }

    @Override protected void onResume() {
        super.onResume();
        updates.resume();
        sync.observe(syncListener);
        sync.schedulePeriodic();
        timer.post(poll);
        refreshScreen();
    }

    @Override protected void onPause() {
        timer.removeCallbacks(poll);
        sync.removeObserver(syncListener);
        updates.pause();
        super.onPause();
    }

    @Override protected void onDestroy() {
        if (boxDialog != null) boxDialog.dismiss();
        super.onDestroy();
    }

    private boolean boxScreen() {
        return screen.equals("box") || screen.equals("item") || screen.equals("qr");
    }

    private void refreshScreen() {
        if (syncStatus != null) updateText(syncStatus, syncMessage());
        if (busy || readingSync || inventory == null || inventory.revision == sync.revision()
                || !(screen.equals("catalog") || boxScreen())) return;
        readingSync = true;
        IO.execute(() -> {
            try {
                Inventory latest = sync.load();
                runOnUiThread(() -> {
                    readingSync = false;
                    if (isDestroyed() || isFinishing() || busy || latest.revision <= inventory.revision) return;
                    if (latest.revision == sync.revision()) applySnapshot(latest);
                    else refreshScreen(); // Coalesce overlapping peer updates into one pass.
                });
            } catch (Exception ignored) { runOnUiThread(() -> readingSync = false); }
        });
    }

    private static void updateText(TextView view, String text) {
        if (!text.contentEquals(view.getText())) view.setText(text);
    }

    private void applySnapshot(Inventory latest) {
        inventory = latest;
        if (screen.equals("catalog")) updateCatalog();
        if (boxScreen()) {
            Inventory.Box current = inventory.find(boxId);
            if (current == null) {
                clearBoxSelection();
                navigate("catalog");
                notice("Коробка удалена на другом устройстве.");
            } else if (screen.equals("box")) updateDetail(current);
        }
    }

    private void clearBoxSelection() {
        if (boxDialog != null) boxDialog.dismiss();
        if (itemDraft != null) clearDraftPhoto();
        itemDraft = null;
        boxId = exportBoxId = null;
    }

    private void trackBoxDialog(Dialog dialog) {
        boxDialog = dialog;
        dialog.setOnDismissListener(closed -> {
            if (boxDialog == dialog) boxDialog = null;
        });
    }

    @Override protected void onSaveInstanceState(Bundle state) {
        snapshotDraft();
        rememberScroll();
        state.putInt("catalogY", catalogY);
        state.putInt("detailY", detailY);
        state.putString("screen", screen);
        state.putString("cloudParent", cloudParent);
        state.putString("backupParent", backupParent);
        state.putString("box", boxId);
        state.putString("search", search);
        state.putBundle("draft", itemDraft);
        state.putString("capture", captureName);
        state.putString("exportBox", exportBoxId);
        super.onSaveInstanceState(state);
    }

    private void render() {
        itemName = null;
        itemQuantity = null;
        Inventory.Box box = inventory.find(boxId);
        if (screen.equals("settings")) { settings(); return; }
        if (screen.equals("cloud")) { cloud(); return; }
        if (screen.equals("backups")) { backups(); return; }
        if (box == null && boxScreen()) {
            clearBoxSelection();
            screen = "catalog";
        }
        switch (screen) {
            case "box": detail(box); break;
            case "item": if (itemDraft != null) editor(); else showBox(box.id); break;
            case "qr": label(box); break;
            default: catalog();
        }
    }

    private void layout(String title, Runnable back) {
        updates.clearViews();
        syncStatus = null;
        resultTitle = boxCount = unitCount = detailName = detailPlace = null;
        sortBar = list = null;
        root = ui.column();
        root.setBackgroundColor(ui.paper);
        root.setFocusableInTouchMode(true);
        // Keep forms and lists readable on tablets and resizable desktop windows.
        root.addOnLayoutChangeListener((view, left, top, right, bottom, l, t, r, b) -> {
            int side = Math.max(0, (right - left - ui.dp(720)) / 2);
            if (view.getPaddingLeft() != side) view.setPadding(side, 0, side, 0);
        });
        header = ui.row();
        header.setPadding(ui.dp(back == null ? 19 : 6), ui.dp(8), ui.dp(9), ui.dp(6));
        if (back != null) header.addView(ui.iconButton("Назад", R.drawable.ic_back, ui.ink, back));
        TextView heading = ui.text(title, back == null ? 28 : 21, ui.ink, true);
        heading.setAccessibilityHeading(true);
        ui.equal(header, heading, back == null ? 0 : 6);
        if (back == null && inventory != null) {
            header.addView(ui.iconButton("Синхронизация", R.drawable.ic_sync, ui.ink, () -> navigate("cloud")));
            header.addView(updates.settingsButton(() -> navigate("settings")));
        }
        root.addView(header);
        scroll = new ScrollView(this);
        scroll.setFillViewport(true);
        scroll.setClipToPadding(false);
        body = ui.column();
        body.setPadding(ui.dp(17), ui.dp(3), ui.dp(17), ui.dp(16));
        scroll.addView(body);
        root.addView(scroll, new LinearLayout.LayoutParams(-1, 0, 1));
        bar = ui.row();
        ui.pad(bar, 17, 11);
        bar.setVisibility(View.GONE);
        root.addView(bar);
        setContentView(root);
        root.requestFocus();
    }

    private void actions(String secondary, Runnable secondaryAction, String primary, Runnable primaryAction) {
        bar.setVisibility(View.VISIBLE);
        if (secondary != null) ui.equal(bar, ui.button(secondary, false, secondaryAction), 0);
        ui.equal(bar, ui.button(primary, true, primaryAction), secondary == null ? 0 : 10);
    }

    private void navigate(String next) {
        hideKeyboard();
        rememberScroll();
        if (next.equals("cloud") && !screen.equals("backups")) cloudParent = screen;
        if (next.equals("backups")) backupParent = screen;
        screen = next;
        render();
        refreshScreen();
    }

    private void rememberScroll() {
        if (scroll != null && screen.equals("catalog")) catalogY = scroll.getScrollY();
        if (scroll != null && screen.equals("box")) detailY = scroll.getScrollY();
    }

    private void restoreScroll(int y) {
        ScrollView page = scroll;
        if (y > 0) page.post(() -> page.scrollTo(0, y));
    }

    private void showBox(String id) {
        if (!id.equals(boxId)) detailY = 0;
        boxId = id;
        navigate("box");
    }

    @Override public void onBackPressed() {
        if (busy) return;
        switch (screen) {
            case "item": cancelItem(); break;
            case "qr": navigate("box"); break;
            case "backups": navigate(backupParent); break;
            case "cloud": navigate(cloudParent); break;
            case "settings":
            case "box": navigate("catalog"); break;
            default:
                if (!search.isEmpty()) {
                    search = "";
                    catalogY = 0;
                    render();
                } else super.onBackPressed();
        }
    }

    private void settings() {
        layout("Настройки", () -> navigate("catalog"));
        ui.add(body, ui.text("Тема оформления", 19, ui.ink, true), 10);
        LinearLayout themes = panel(ui.surface, 18);
        ui.pad(themes, 8, 6);
        String[] choices = {"Как в системе", "Светлая", "Тёмная"};
        for (int i = 0; i < choices.length; i++) {
            int choice = i;
            TextView option = ui.text(choices[i], 16, choice == theme ? ui.accent : ui.ink, choice == theme);
            option.setGravity(Gravity.CENTER_VERTICAL);
            ui.pad(option, 12, 12);
            option.setMinHeight(ui.dp(50));
            option.setSelected(choice == theme);
            if (choice == theme) option.setCompoundDrawables(null, null, ui.icon(R.drawable.ic_check, ui.accent, 22), null);
            option.setBackground(ui.touch(choice == theme ? ui.soft : Color.TRANSPARENT, 12, 0));
            option.setOnClickListener(v -> {
                if (theme == choice) return;
                getPreferences(MODE_PRIVATE).edit().putInt("theme", choice).apply();
                recreate();
            });
            ui.add(themes, option, 2);
        }
        ui.add(body, themes, 10);
        ui.add(body, ui.text("Данные", 19, ui.ink, true), 22);
        option("Синхронизация", sync.connected() ? sync.accountLabel() : "Только на этом устройстве",
                R.drawable.ic_sync, () -> navigate("cloud"));
        option("Резервные копии", "Файлы, Google Диск и DocSpace", R.drawable.ic_archive, () -> navigate("backups"));
        updates.addTo(body);
    }

    private void option(String title, String detail, int icon, Runnable click) {
        LinearLayout row = ui.row();
        row.setBackground(ui.touch(ui.surface, 16, ui.line));
        ui.pad(row, 14, 14);
        ImageView symbol = new ImageView(this);
        symbol.setImageDrawable(ui.icon(icon, ui.accent, 24));
        row.addView(symbol, new LinearLayout.LayoutParams(ui.dp(26), ui.dp(26)));
        LinearLayout copy = ui.column();
        ui.equal(row, copy, 13);
        ui.add(copy, ui.text(title, 16, ui.ink, true), 0);
        ui.add(copy, ui.text(detail, 14, ui.muted, false), 3);
        addChevron(row);
        row.setOnClickListener(v -> click.run());
        ui.add(body, row, 9);
    }

    private void addChevron(LinearLayout row) {
        ImageView arrow = new ImageView(this);
        arrow.setImageDrawable(ui.icon(R.drawable.ic_chevron, ui.muted, 18));
        row.addView(arrow, new LinearLayout.LayoutParams(ui.dp(18), ui.dp(18)));
    }

    private void catalog() {
        layout("Коробки", null);
        LinearLayout overview = ui.row();
        overview.setBackground(ui.banner());
        overview.setPadding(ui.dp(19), ui.dp(9), ui.dp(10), ui.dp(9));
        LinearLayout totals = ui.column();
        ui.equal(overview, totals, 0);
        boxCount = ui.text("", 24, Color.WHITE, true);
        unitCount = ui.text("", 16, 0xFFEDEAFF, false);
        ui.add(totals, boxCount, 0);
        ui.add(totals, unitCount, 2);
        ImageView art = new ImageView(this);
        art.setImageResource(R.drawable.box_stack);
        overview.addView(art, new LinearLayout.LayoutParams(ui.dp(110), ui.dp(85)));
        ui.add(body, overview, 1);
        if (sync.connected()) {
            syncStatus = ui.shortText(syncMessage(), 13, ui.muted, false);
            ui.prefix(syncStatus, sync.meshConnected() ? R.drawable.ic_mesh : R.drawable.ic_cloud, ui.accent, 18);
            ui.pad(syncStatus, 2, 8);
            syncStatus.setOnClickListener(v -> navigate("cloud"));
            ui.add(body, syncStatus, 1);
        }

        FrameLayout searchBox = new FrameLayout(this);
        EditText filter = ui.field("Найти коробку или предмет", search, 120);
        filter.setInputType(InputType.TYPE_CLASS_TEXT);
        filter.setImeOptions(EditorInfo.IME_ACTION_SEARCH);
        filter.setTextSize(15);
        filter.setPadding(ui.dp(14), ui.dp(10), ui.dp(search.isEmpty() ? 10 : 47), ui.dp(10));
        ui.prefix(filter, R.drawable.ic_search, ui.muted, 21);
        filter.setCompoundDrawablePadding(ui.dp(10));
        searchBox.addView(filter, new FrameLayout.LayoutParams(-1, -2));
        View clear = ui.iconButton("Очистить поиск", R.drawable.ic_clear, ui.muted, () -> filter.setText(""));
        clear.setVisibility(search.isEmpty() ? View.GONE : View.VISIBLE);
        searchBox.addView(clear, new FrameLayout.LayoutParams(ui.dp(48), ui.dp(48), Gravity.END | Gravity.CENTER_VERTICAL));
        ui.add(body, searchBox, sync.connected() ? 1 : 14);

        LinearLayout toolbar = ui.row();
        resultTitle = ui.text("", 18, ui.ink, true);
        resultTitle.setAccessibilityHeading(true);
        ui.equal(toolbar, resultTitle, 0);
        TextView sort = ui.text(SORTS[order], 14, ui.accent, true);
        ui.prefix(sort, R.drawable.ic_sort, ui.accent, 17);
        ui.pad(sort, 6, 8);
        sort.setMinHeight(ui.dp(48));
        sort.setBackground(ui.touch(Color.TRANSPARENT, 12, 0));
        sort.setOnClickListener(v -> new AlertDialog.Builder(this).setTitle("Сортировка")
                .setSingleChoiceItems(SORTS, order, (dialog, selected) -> {
                    dialog.dismiss();
                    order = selected;
                    getPreferences(MODE_PRIVATE).edit().putInt("order", order).apply();
                    sort.setText(SORTS[order]);
                    showMatchingBoxes();
                }).setNegativeButton("Отмена", null).show());
        toolbar.addView(sort);
        sortBar = toolbar;
        ui.add(body, sortBar, 5);
        list = ui.column();
        ui.add(body, list, 0);
        filter.setOnFocusChangeListener((v, focused) -> {
            overview.setVisibility(focused ? View.GONE : View.VISIBLE);
            if (syncStatus != null) syncStatus.setVisibility(focused ? View.GONE : View.VISIBLE);
            if (focused) scroll.scrollTo(0, 0);
            else refreshScreen();
        });
        filter.setOnEditorActionListener((v, action, key) -> {
            if (action != EditorInfo.IME_ACTION_SEARCH) return false;
            hideKeyboard();
            root.requestFocus();
            return true;
        });
        filter.addTextChangedListener(new TextWatcher() {
            @Override public void beforeTextChanged(CharSequence value, int start, int count, int after) { }
            @Override public void onTextChanged(CharSequence value, int start, int before, int count) {
                search = value.toString();
                clear.setVisibility(search.isEmpty() ? View.GONE : View.VISIBLE);
                filter.setPadding(ui.dp(14), ui.dp(10), ui.dp(search.isEmpty() ? 10 : 47), ui.dp(10));
                showMatchingBoxes();
            }
            @Override public void afterTextChanged(Editable value) { }
        });
        updateCatalog();
        restoreScroll(catalogY);
        bar.setVisibility(View.VISIBLE);
        ui.equal(bar, ui.action("Коробка", R.drawable.ic_plus, false, () -> boxForm(null)), 0);
        ui.equal(bar, ui.action("Сканер QR", R.drawable.ic_scan, true,
                () -> launch(new Intent(this, ScannerActivity.class), SCAN)), 10);
    }

    private static long units(Inventory.Box box) {
        long amount = 0;
        for (Inventory.Item item : box.items) amount += item.quantity;
        return amount;
    }

    private String normalize(String value) { return value.toLowerCase(russian).replace('ё', 'е'); }

    private void updateCatalog() {
        long total = 0;
        for (Inventory.Box box : inventory.boxes) total += units(box);
        updateText(boxCount, count(inventory.boxes.size(), "коробка", "коробки", "коробок"));
        updateText(unitCount, count(total, "предмет", "предмета", "предметов"));
        sortBar.setVisibility(inventory.boxes.isEmpty() ? View.GONE : View.VISIBLE);
        showMatchingBoxes();
    }

    private void showMatchingBoxes() {
        InventoryRows rows = new InventoryRows(list, scroll);
        int matches = 0;
        String query = normalize(search.trim());
        String id = BoxQr.idFromCode(query);
        if (id != null) query = id;
        List<Inventory.Box> boxes = new ArrayList<>(inventory.boxes);
        Collator alphabetical = Collator.getInstance(russian);
        alphabetical.setStrength(Collator.PRIMARY);
        Comparator<Inventory.Box> byName = Comparator.comparing(box -> box.name, alphabetical);
        if (order == 1) boxes.sort(byName);
        if (order == 2) boxes.sort(Comparator.comparing((Inventory.Box box) -> box.place.isEmpty())
                .thenComparing(box -> box.place, alphabetical).thenComparing(byName));
        if (order == 3) boxes.sort(Comparator.comparingLong(MainActivity::units).reversed().thenComparing(byName));

        for (Inventory.Box box : boxes) {
            String match = null;
            boolean direct = normalize(box.name + " " + box.place + " " + box.id).contains(query);
            if (!direct) {
                for (Inventory.Item item : box.items) {
                    if (normalize(item.name).contains(query)) { match = item.name; break; }
                }
                if (match == null) continue;
            }
            String matchedName = match;
            long amount = units(box);
            rows.add(box.id, ui.dp(matches++ == 0 ? 1 : 9), () -> boxTile(box, matchedName, amount),
                    box.name, box.place, matchedName, amount);
        }
        updateText(resultTitle, query.isEmpty() ? "Все коробки" : "Найдено · " + matches);
        if (matches == 0) rows.add("empty", 0, this::emptyCatalog, inventory.boxes.isEmpty(), sync.connected());
        rows.finish();
    }

    private View emptyCatalog() {
        LinearLayout content = ui.column();
        if (inventory.boxes.isEmpty()) {
            empty(content, "Пока нет коробок", sync.connected()
                    ? "Создайте первую коробку или дождитесь обновления общей базы."
                    : "Нажмите «+ Коробка», чтобы добавить первую коробку, или подключитесь к общей базе.");
            if (!sync.connected())
                ui.add(content, ui.action("Подключить базу", R.drawable.ic_sync, false, () -> navigate("cloud")), 14);
        } else empty(content, "Ничего не найдено", "Попробуйте другое название, место хранения или ID коробки.");
        return content;
    }

    private View boxTile(Inventory.Box box, String match, long amount) {
        LinearLayout tile = ui.row();
        ui.pad(tile, 12, 13);
        tile.setBackground(ui.touch(ui.surface, 17, ui.line));
        ImageView icon = new ImageView(this);
        icon.setBackground(ui.shape(ui.soft, 13));
        icon.setImageDrawable(ui.icon(R.drawable.ic_box, ui.accent, 26));
        ui.pad(icon, 10, 10);
        tile.addView(icon, new LinearLayout.LayoutParams(ui.dp(46), ui.dp(46)));
        LinearLayout copy = ui.column();
        ui.equal(tile, copy, 12);
        ui.add(copy, ui.shortText(box.name, 17, ui.ink, true), 0);
        boolean location = !box.place.isEmpty();
        TextView subtitle = ui.shortText(location ? box.place : shortId(box), 13, ui.muted, false);
        if (location) ui.prefix(subtitle, R.drawable.ic_place, ui.muted, 14);
        ui.add(copy, subtitle, 3);
        if (match != null) ui.add(copy, ui.shortText(match, 14, ui.accent, true), 5);
        TextView quantity = ui.text(amount == 0 ? "Пусто" : amount + " шт.", 13, ui.muted, true);
        ui.pad(quantity, 8, 0);
        tile.addView(quantity);
        addChevron(tile);
        String id = box.id;
        tile.setOnClickListener(view -> showBox(id));
        return tile;
    }

    private String shortId(Inventory.Box box) {
        return "ID " + box.id.substring(0, 8).toUpperCase(Locale.ROOT);
    }

    private void detail(Inventory.Box box) {
        layout("Коробка", () -> navigate("catalog"));
        header.addView(ui.iconButton("Изменить коробку", R.drawable.ic_edit, ui.ink, () -> {
            Inventory.Box current = inventory.find(box.id);
            if (current != null) boxForm(current);
        }));
        header.addView(ui.iconButton("Удалить коробку", R.drawable.ic_delete, deleteColor(), () -> {
            Inventory.Box current = inventory.find(box.id);
            if (current != null) confirmDeleteBox(current);
        }));
        LinearLayout hero = panel(ui.accent, 20);
        hero.setBackground(ui.banner());
        detailName = ui.text("", 25, Color.WHITE, true);
        ui.add(hero, detailName, 0);
        detailPlace = ui.text("", 15, 0xFFEDEAFF, false);
        ui.prefix(detailPlace, R.drawable.ic_place, 0xFFEDEAFF, 17);
        ui.add(hero, detailPlace, 5);
        LinearLayout tools = ui.row();
        TextView id = ui.text(shortId(box), 13, Color.WHITE, true);
        ui.prefix(id, R.drawable.ic_copy, Color.WHITE, 16);
        id.setMinHeight(ui.dp(48));
        id.setGravity(Gravity.CENTER_VERTICAL);
        id.setContentDescription("Скопировать ID коробки " + box.id);
        id.setOnClickListener(v -> copyId(box));
        ui.equal(tools, id, 0);
        Button qr = ui.button("QR-этикетка", false, () -> navigate("qr"));
        qr.setBackground(ui.touch(Color.WHITE, 12, 0));
        qr.setTextColor(0xFF493BA3);
        ui.prefix(qr, R.drawable.ic_qr, 0xFF493BA3, 19);
        qr.setTextSize(14);
        tools.addView(qr);
        ui.add(hero, tools, 16);
        ui.add(body, hero, 0);

        LinearLayout title = ui.row();
        ui.equal(title, ui.text("Содержимое", 19, ui.ink, true), 0);
        unitCount = ui.text("", 15, ui.muted, true);
        title.addView(unitCount);
        ui.add(body, title, 19);
        list = ui.column();
        ui.add(body, list, 0);
        updateDetail(box);
        restoreScroll(detailY);
        bar.setVisibility(View.VISIBLE);
        ui.equal(bar, ui.action("Добавить предмет", R.drawable.ic_plus, true, () -> beginItem(null)), 0);
    }

    private void updateDetail(Inventory.Box box) {
        updateText(detailName, box.name);
        updateText(detailPlace, box.place);
        detailPlace.setVisibility(box.place.isEmpty() ? View.GONE : View.VISIBLE);
        updateText(unitCount, units(box) + " шт.");
        InventoryRows rows = new InventoryRows(list, scroll);
        if (box.items.isEmpty()) rows.add("empty", 0, () -> {
            LinearLayout content = ui.column();
            empty(content, "Коробка пока пуста", "Добавьте предметы, количество и фотографии.");
            return content;
        });
        for (Inventory.Item item : box.items) {
            rows.add(item.id, ui.dp(9), () -> itemTile(item), item.name, item.quantity, item.photo);
        }
        rows.finish();
    }

    private View itemTile(Inventory.Item item) {
        LinearLayout tile = ui.row();
        tile.setPadding(ui.dp(12), ui.dp(11), ui.dp(5), ui.dp(11));
        tile.setBackground(ui.touch(ui.surface, 17, ui.line));
        if (item.photo != null) {
            ImageView thumb = image(item.photo, 160, true);
            thumb.setContentDescription("Увеличить фото · " + item.name);
            thumb.setOnClickListener(v -> photoPreview(item.name, item.photo));
            tile.addView(thumb, new LinearLayout.LayoutParams(ui.dp(50), ui.dp(50)));
        }
        LinearLayout copy = ui.column();
        ui.equal(tile, copy, item.photo != null ? 11 : 3);
        ui.add(copy, ui.text(item.name, 16, ui.ink, true), 0);
        ui.add(copy, ui.text(item.quantity + " шт.", 14, ui.muted, false), 3);
        tile.addView(ui.iconButton("Извлечь · " + item.name, R.drawable.ic_minus, ui.accent,
                () -> changeUnits(item, false)));
        tile.addView(ui.iconButton("Пополнить · " + item.name, R.drawable.ic_plus, ui.accent,
                () -> changeUnits(item, true)));
        tile.setOnClickListener(view -> beginItem(item));
        return tile;
    }

    private void copyId(Inventory.Box box) {
        getSystemService(ClipboardManager.class).setPrimaryClip(ClipData.newPlainText("ID коробки", box.id));
        notice("Полный ID коробки скопирован");
    }

    private void photoPreview(String title, String photo) {
        ImageView preview = image(photo, 1080, false);
        preview.setAdjustViewBounds(true);
        trackBoxDialog(new AlertDialog.Builder(this).setTitle(title).setView(preview).setPositiveButton("Закрыть", null).show());
    }

    private LinearLayout panel(int color, int radius) {
        LinearLayout panel = ui.column();
        ui.pad(panel, 16, 16);
        panel.setBackground(ui.shape(color, radius));
        return panel;
    }

    private void empty(LinearLayout parent, String title, String message) {
        LinearLayout panel = panel(ui.soft, 17);
        ui.add(panel, ui.text(title, 18, ui.ink, true), 0);
        ui.add(panel, ui.text(message, 15, ui.muted, false), 5);
        ui.add(parent, panel, 10);
    }

    private static String count(long number, String one, String few, String many) {
        long tens = number % 100;
        long last = number % 10;
        return number + " " + (tens >= 11 && tens <= 14 ? many : last == 1 ? one : last >= 2 && last <= 4 ? few : many);
    }

    private int deleteColor() { return ui.dark ? 0xFFFFA4AD : 0xFFB42336; }

    private void confirmDeleteBox(Inventory.Box box) {
        LinearLayout form = ui.column();
        ui.pad(form, 22, 12);
        LinearLayout summary = panel(ui.paper, 14);
        ui.add(summary, ui.text(box.name, 18, ui.ink, true), 0);
        String location = box.place.isEmpty() ? shortId(box) : box.place + " · " + shortId(box);
        ui.add(summary, ui.text(location, 14, ui.muted, false), 3);
        int photos = 0;
        for (Inventory.Item item : box.items) if (item.photo != null) photos++;
        String contents = box.items.isEmpty() ? "Коробка пуста"
                : count(box.items.size(), "позиция", "позиции", "позиций") + " · " + units(box) + " шт. · " + photos + " фото";
        ui.add(summary, ui.text(contents, 15, ui.ink, true), 9);
        ui.add(form, summary, 0);
        String scope = sync.connected() || sync.hasJournal()
                ? "После синхронизации коробка и её содержимое исчезнут из каталога на всех устройствах."
                : "Коробка и её содержимое исчезнут из каталога.";
        ui.add(form, ui.text(scope + " QR-код больше не откроет коробку.", 15, ui.ink, false), 14);
        ui.add(form, ui.text("Отменить удаление нельзя.", 15, deleteColor(), true), 10);
        AlertDialog dialog = new AlertDialog.Builder(this).setTitle("Удалить коробку?")
                .setView(scrollable(form)).setNegativeButton("Отмена", null)
                .setPositiveButton("Удалить", (d, which) -> deleteBox(box)).show();
        trackBoxDialog(dialog);
        dialog.getButton(AlertDialog.BUTTON_POSITIVE).setTextColor(deleteColor());
        Button cancel = dialog.getButton(AlertDialog.BUTTON_NEGATIVE);
        cancel.setFocusedByDefault(true);
        cancel.requestFocus();
    }

    private void deleteBox(Inventory.Box expected) {
        work(null, "Удаляем коробку…", () -> sync.deleteBox(expected), changed -> {
            inventory = changed;
            clearBoxSelection();
            navigate("catalog");
            notice("Коробка удалена.");
        }, error -> {
            if (error instanceof IllegalStateException) {
                notice("Коробка изменилась или уже удалена. Проверьте каталог.");
            } else notice("Не удалось удалить коробку. Повторите попытку.");
        });
    }

    private void boxForm(Inventory.Box previous) {
        LinearLayout form = ui.column();
        ui.pad(form, 20, 6);
        EditText name = ui.field("Например, Зимние вещи", previous == null ? "" : previous.name, Inventory.NAME_LIMIT);
        EditText place = ui.field("Например, шкаф в прихожей", previous == null ? "" : previous.place, Inventory.PLACE_LIMIT);
        formField(form, "Название коробки", name);
        formField(form, "Место хранения", place);
        AlertDialog dialog = new AlertDialog.Builder(this).setTitle(previous == null ? "Новая коробка" : "Изменить коробку")
                .setView(scrollable(form)).setNegativeButton("Отмена", null).setPositiveButton("Сохранить", null).create();
        dialog.show();
        if (previous != null) trackBoxDialog(dialog);
        dialog.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener(view -> {
            String title = value(name);
            if (title.isEmpty()) { name.setError("Введите название"); return; }
            String id = previous == null ? Inventory.newId() : previous.id;
            String location = value(place);
            dialog.dismiss();
            edit(next -> {
                if (previous == null) next.boxes.add(0, new Inventory.Box(id, title, location));
                else {
                    Inventory.Box box = requireBox(next, id);
                    box.name = title;
                    box.place = location;
                }
            }, () -> showBox(id));
        });
    }

    private void beginItem(Inventory.Item item) {
        itemDraft = new Bundle();
        if (item != null) {
            itemDraft.putString("id", item.id);
            itemDraft.putString("name", item.name);
            itemDraft.putString("quantity", Integer.toString(item.quantity));
            itemDraft.putString("originalName", item.name);
            itemDraft.putInt("originalQuantity", item.quantity);
            itemDraft.putString("photo", item.photo);
            itemDraft.putString("original", item.photo);
        }
        navigate("item");
    }

    private void editor() {
        boolean existing = itemDraft.containsKey("id");
        layout(existing ? "Изменить предмет" : "Новый предмет", this::cancelItem);
        itemName = ui.field("Например, настольная лампа", itemDraft.getString("name", ""), Inventory.NAME_LIMIT);
        itemQuantity = ui.field("1", itemDraft.getString("quantity", "1"), 6);
        itemQuantity.setInputType(InputType.TYPE_CLASS_NUMBER);
        formField(body, "Название предмета", itemName);
        itemQuantity.setGravity(Gravity.CENTER);
        itemQuantity.setSelectAllOnFocus(true);
        itemQuantity.setId(View.generateViewId());
        TextView amount = ui.text("Количество, шт.", 15, ui.ink, true);
        amount.setLabelFor(itemQuantity.getId());
        ui.add(body, amount, 16);
        LinearLayout stepper = ui.row();
        stepper.addView(ui.iconButton("Уменьшить количество", R.drawable.ic_minus, ui.accent, () -> step(-1)));
        ui.equal(stepper, itemQuantity, 0);
        stepper.addView(ui.iconButton("Увеличить количество", R.drawable.ic_plus, ui.accent, () -> step(1)));
        ui.add(body, stepper, 6);
        ui.add(body, ui.text("Фотография", 18, ui.ink, true), 23);
        String photo = itemDraft.getString("photo");
        if (photo != null) {
            ImageView image = image(photo, 720, false);
            LinearLayout.LayoutParams placement = new LinearLayout.LayoutParams(-1, ui.dp(210));
            placement.topMargin = ui.dp(8);
            body.addView(image, placement);
        }
        LinearLayout photoActions = ui.row();
        ui.equal(photoActions, ui.action("Галерея", R.drawable.ic_photo, false, () -> openDocument("image/*", PHOTO)), 0);
        ui.equal(photoActions, ui.action("Камера", R.drawable.ic_camera, false, this::takePhoto), 9);
        ui.add(body, photoActions, 8);
        if (photo != null) {
            ui.add(body, ui.button("Убрать фотографию", false, () -> changePhoto(null)), 7);
        }
        actions(null, null, "Сохранить предмет", this::saveItem);
    }

    private void step(int delta) {
        try {
            int amount = Integer.parseInt(value(itemQuantity));
            itemQuantity.setText(String.valueOf(Math.max(1, Math.min(Inventory.QUANTITY_LIMIT, amount + delta))));
        } catch (NumberFormatException ignored) {
            itemQuantity.setText("1");
        }
        itemQuantity.setSelection(itemQuantity.length());
    }

    private void formField(LinearLayout form, String label, EditText input) {
        TextView caption = ui.text(label, 15, ui.ink, true);
        input.setId(View.generateViewId());
        caption.setLabelFor(input.getId());
        ui.add(form, caption, 10);
        ui.add(form, input, 5);
    }

    private ImageView image(String id, int preferred, boolean thumb) {
        ImageView view = new ImageView(this);
        view.setBackground(ui.shape(ui.soft, 11));
        view.setClipToOutline(true);
        view.setScaleType(thumb ? ImageView.ScaleType.CENTER_CROP : ImageView.ScaleType.FIT_CENTER);
        view.setContentDescription("Фотография предмета");
        String path = files.photo(id).getPath();
        BitmapFactory.Options size = new BitmapFactory.Options();
        size.inJustDecodeBounds = true;
        BitmapFactory.decodeFile(path, size);
        BitmapFactory.Options sample = new BitmapFactory.Options();
        sample.inSampleSize = 1;
        while (Math.max(size.outWidth, size.outHeight) / sample.inSampleSize > preferred * 2) sample.inSampleSize *= 2;
        view.setImageBitmap(BitmapFactory.decodeFile(path, sample));
        return view;
    }

    private void snapshotDraft() {
        if (itemDraft != null && itemName != null && itemQuantity != null) {
            itemDraft.putString("name", value(itemName));
            itemDraft.putString("quantity", value(itemQuantity));
        }
    }

    private void changePhoto(String photo) {
        snapshotDraft();
        clearDraftPhoto();
        itemDraft.putString("photo", photo);
        render();
    }

    private void clearDraftPhoto() {
        String photo = itemDraft.getString("photo");
        if (photo != null && !photo.equals(itemDraft.getString("original"))) files.photo(photo).delete();
    }

    private void cancelItem() {
        if (itemDraft != null) clearDraftPhoto();
        itemDraft = null;
        navigate("box");
    }

    private void saveItem() {
        snapshotDraft();
        String name = itemDraft.getString("name");
        if (name.isEmpty()) { itemName.setError("Введите название"); return; }
        int quantity = quantity(itemQuantity, Inventory.QUANTITY_LIMIT);
        if (quantity == 0) return;
        String id = itemDraft.getString("id");
        String photo = itemDraft.getString("photo");
        String oldName = itemDraft.getString("originalName");
        String oldPhoto = itemDraft.getString("original");
        int delta = quantity - itemDraft.getInt("originalQuantity", 0);
        edit(next -> {
            Inventory.Box box = requireBox(next, boxId);
            Inventory.Item current = box.find(id);
            if (current == null) {
                if (delta > 0) box.items.add(0, new Inventory.Item(id == null ? Inventory.newId() : id, name, delta, photo));
                return;
            }
            int revised = Math.min(Inventory.QUANTITY_LIMIT, current.quantity + delta);
            int index = box.items.indexOf(current);
            if (revised <= 0) box.items.remove(index);
            else box.items.set(index, new Inventory.Item(id, name.equals(oldName) ? current.name : name, revised,
                    java.util.Objects.equals(photo, oldPhoto) ? current.photo : photo));
        }, () -> {
            if (id == null) detailY = 0;
            itemDraft = null;
            navigate("box");
        });
    }

    private void changeUnits(Inventory.Item item, boolean add) {
        String targetId = boxId;
        int maximum = add ? Inventory.QUANTITY_LIMIT - item.quantity : item.quantity;
        if (maximum < 1) { notice("Достигнут предел количества."); return; }
        LinearLayout form = ui.column();
        ui.pad(form, 20, 6);
        EditText amount = ui.field("Количество", "1", 6);
        amount.setInputType(InputType.TYPE_CLASS_NUMBER);
        amount.setSelectAllOnFocus(true);
        String action = add ? "Пополнить" : "Извлечь";
        formField(form, (add ? "Сколько добавить?" : "Сколько извлечь?") + " В коробке " + item.quantity + " шт.", amount);
        if (!add && maximum > 1)
            ui.add(form, ui.button("Выбрать всё", false, () -> amount.setText(String.valueOf(maximum))), 8);
        AlertDialog dialog = new AlertDialog.Builder(this).setTitle(item.name).setView(scrollable(form))
                .setNegativeButton("Отмена", null).setPositiveButton(action, null).create();
        dialog.show();
        trackBoxDialog(dialog);
        dialog.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener(view -> {
            int count = quantity(amount, maximum);
            if (count == 0) return;
            dialog.dismiss();
            edit(next -> {
                Inventory.Box target = requireBox(next, targetId);
                Inventory.Item old = target.find(item.id);
                if (old == null) return;
                int index = target.items.indexOf(old);
                int revised = Math.min(Inventory.QUANTITY_LIMIT, old.quantity + (add ? count : -count));
                if (revised <= 0) target.items.remove(index);
                else target.items.set(index, new Inventory.Item(old.id, old.name, revised, old.photo));
            }, () -> updateDetail(inventory.find(targetId)));
        });
    }

    private ScrollView scrollable(View form) {
        ScrollView container = new ScrollView(this);
        container.addView(form);
        return container;
    }

    private int quantity(EditText field, int maximum) {
        try {
            int number = Integer.parseInt(value(field));
            if (number >= 1 && number <= maximum) return number;
        } catch (NumberFormatException ignored) { }
        field.setError("Введите число от 1 до " + maximum);
        return 0;
    }

    // A peer may have removed the box between opening the editor and saving it.
    private static Inventory.Box requireBox(Inventory snapshot, String id) {
        Inventory.Box box = snapshot.find(id);
        if (box == null) throw new IllegalStateException("Коробка уже удалена");
        return box;
    }

    private void edit(Consumer<Inventory> change, Runnable after) {
        hideKeyboard();
        work("Сохраняем…", "Не удалось сохранить изменения", () -> sync.edit(change),
                changed -> { inventory = changed; after.run(); });
    }

    private void label(Inventory.Box box) {
        layout("QR-этикетка", () -> navigate("box"));
        LinearLayout card = panel(Color.WHITE, 22);
        TextView name = ui.text(box.name, 23, 0xFF242239, true);
        name.setGravity(Gravity.CENTER);
        ui.add(card, name, 0);
        ImageView code = new ImageView(this);
        code.setImageBitmap(BoxQr.bitmap(box.id));
        code.setContentDescription("QR-код коробки " + box.name);
        code.setScaleType(ImageView.ScaleType.FIT_CENTER);
        LinearLayout.LayoutParams placement = new LinearLayout.LayoutParams(-1, ui.dp(240));
        card.addView(code, placement);
        TextView id = ui.text(box.id, 13, 0xFF625E76, false);
        id.setGravity(Gravity.CENTER);
        id.setTextIsSelectable(true);
        ui.add(card, id, 0);
        ui.add(body, card, 3);
        ui.add(body, ui.action("Копировать ID", R.drawable.ic_copy, false, () -> copyId(box)), 12);
        ui.add(body, ui.text("Приклейте этикетку к коробке и откройте её содержимое встроенным сканером.", 15, ui.muted, false), 12);
        actions("Сохранить PDF", () -> {
            exportBoxId = box.id;
            createDocument("application/pdf", "Box-" + box.id.substring(0, 8) + ".pdf", PDF);
        }, "Печать", () -> {
            try {
                getSystemService(PrintManager.class).print("Этикетка " + box.name, BoxQr.printer(this, box),
                        new PrintAttributes.Builder().setMediaSize(PrintAttributes.MediaSize.ISO_A4).build());
            } catch (RuntimeException error) { notice("Печать недоступна на этом устройстве."); }
        });
    }

    private String syncMessage() {
        String summary = syncSummary();
        return screen.equals("cloud") && sync.backgroundRestricted()
                ? summary + "\n\nAndroid ограничил фоновую синхронизацию. Оставьте приложение открытым для обмена."
                : summary;
    }

    private String syncSummary() {
        DocSpaceIssue issue = sync.portalIssue();
        if (issue != null && screen.equals("cloud")) {
            return issue.title + "\n" + issue.detail + "\n\n" + issue.hint + "\n\n" + lastSyncTime();
        }
        String current = sync.status();
        if (!current.isEmpty()) return current;
        return lastSyncTime();
    }

    private String lastSyncTime() {
        if (sync.lastSync() == 0) return "Первая синхронизация ещё не завершена";
        String time = java.text.DateFormat.getDateTimeInstance(java.text.DateFormat.SHORT,
                java.text.DateFormat.SHORT, russian).format(new Date(sync.lastSync()));
        return "Последняя синхронизация: " + time;
    }

    private void cloud() {
        layout("Синхронизация", () -> navigate(cloudParent));
        if (sync.connected()) {
            LinearLayout status = panel(ui.soft, 18);
            ui.add(status, ui.text(sync.accountLabel(), 17, ui.ink, true), 0);
            syncStatus = ui.text(syncMessage(), 14, ui.muted, false);
            ui.add(status, syncStatus, 5);
            ui.add(status, ui.button("Синхронизировать сейчас", true, this::syncNow), 11);
            if (sync.portalConnected()) ui.add(status, ui.action("Диагностика DocSpace",
                    R.drawable.ic_search, false, this::diagnoseDocSpace), 7);
            ui.add(status, ui.button("Отключить", false, () ->
                    new AlertDialog.Builder(this).setTitle("Отключить синхронизацию?")
                            .setMessage("Коробки останутся доступны на этом телефоне.")
                            .setNegativeButton("Отмена", null).setPositiveButton("Отключить", (dialog, button) ->
                                    work("Отключаем…", "Не удалось отключить синхронизацию",
                                            () -> { sync.disconnect(); return true; }, done -> render())).show()), 7);
            ui.add(body, status, 5);
        }
        ui.add(body, ui.text(sync.connected() ? "Сменить хранилище" : "Подключить базу", 20, ui.ink, true), 14);
        option("Локальная сеть (Mesh)", "Обмен по общей фразе в одной сети Wi-Fi", R.drawable.ic_mesh,
                () -> { if (sync.hasMeshCatalog()) meshForm(); else confirmConnection(this::meshForm); });
        option("Google Диск", "Один аккаунт Google на всех устройствах", R.drawable.ic_cloud,
                () -> confirmConnection(this::googleConnect));
        option("ONLYOFFICE DocSpace", "API-ключ и папка на вашем портале", R.drawable.ic_folder,
                () -> docForm(DocAction.SYNC));
        option("Резервные копии", "Сохранить архив с фотографиями", R.drawable.ic_archive, () -> navigate("backups"));
    }

    private void syncNow() {
        work("Синхронизация…", "Не удалось связаться с хранилищем",
                () -> { sync.refresh(true); return sync.load(); }, this::reloaded);
    }

    private void confirmConnection(Runnable action) {
        if (inventory.boxes.isEmpty() && !sync.showingMeshCatalog() && !sync.hasJournal()) { action.run(); return; }
        String message = sync.showingMeshCatalog()
                ? "В выбранное облако попадут прежние данные телефона и подключённых ранее облаков. "
                    + "Данные Mesh останутся отдельно. Чтобы вернуться к ним, введите фразу сети."
                : "В выбранную базу попадут данные телефона и подключённых ранее облаков. "
                    + "Коробки из общей базы появятся на телефоне.";
        new AlertDialog.Builder(this).setTitle("Объединить данные?")
                .setMessage(message)
                .setNegativeButton("Отмена", null).setPositiveButton("Подключить", (dialog, button) -> action.run()).show();
    }

    private void meshForm() {
        LinearLayout form = ui.column();
        ui.pad(form, 20, 6);
        EditText phrase = ui.field("Любая общая фраза", "", 256);
        phrase.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_PASSWORD);
        phrase.setSaveEnabled(false);
        phrase.setImportantForAutofill(View.IMPORTANT_FOR_AUTOFILL_NO);
        ui.add(form, ui.text("Подключите устройства к одной локальной сети и введите на каждом ту же фразу.",
                15, ui.muted, false), 4);
        formField(form, "Фраза сети", phrase);
        AlertDialog dialog = new AlertDialog.Builder(this).setTitle("Локальная сеть (Mesh)").setView(scrollable(form))
                .setPositiveButton("Подключить", null).setNegativeButton("Отмена", null).create();
        dialog.show();
        dialog.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener(view -> {
            String secret;
            try { secret = MeshProtocol.phrase(phrase.getText().toString()); }
            catch (IllegalArgumentException invalid) { phrase.setError(invalid.getMessage()); return; }
            phrase.setText("");
            dialog.dismiss();
            work("Подключаем локальную сеть…", "Не удалось запустить локальный обмен",
                    () -> { sync.connectMesh(secret); return sync.load(); }, this::reloaded);
        });
    }

    private void googleConnect() {
        Identity.getAuthorizationClient(this).authorize(SyncController.googleRequest(""))
                .addOnSuccessListener(this, result -> {
                    if (!result.hasResolution()) { googleAuthorized(result); return; }
                    try {
                        startIntentSenderForResult(result.getPendingIntent().getIntentSender(), GOOGLE_AUTH, null, 0, 0, 0);
                    } catch (Exception error) { notice("Не удалось открыть вход в Google."); }
                }).addOnFailureListener(this, error -> notice("Вход в Google недоступен. Проверьте Google Play Services и настройку OAuth."));
    }

    private void googleAuthorized(AuthorizationResult result) {
        String token = result.getAccessToken();
        if (token == null) { notice("Google не предоставил доступ к Диску."); return; }
        work("Подключаем Google Диск…", "Не удалось подключить Google Диск",
                () -> { sync.connectDrive(token); return sync.load(); }, this::reloaded);
    }

    private enum DocAction {
        SYNC("DocSpace", "Подключить"),
        UPLOAD("Копия в DocSpace", "Загрузить"),
        RESTORE("Копия из DocSpace", "Далее");

        final String title, button;
        DocAction(String title, String button) { this.title = title; this.button = button; }
    }

    private Dialog docWindow(LinearLayout content, String title) {
        Dialog dialog = new Dialog(this);
        dialog.requestWindowFeature(android.view.Window.FEATURE_NO_TITLE);
        dialog.setTitle(title);
        dialog.setContentView(scrollable(content));
        dialog.getWindow().setBackgroundDrawable(ui.shape(ui.paper, 22));
        dialog.getWindow().setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE
                | WindowManager.LayoutParams.SOFT_INPUT_STATE_ALWAYS_HIDDEN);
        dialog.show();
        int width = Math.min(ui.dp(460), getResources().getDisplayMetrics().widthPixels - ui.dp(32));
        dialog.getWindow().setLayout(width, WindowManager.LayoutParams.WRAP_CONTENT);
        return dialog;
    }

    private void diagnoseDocSpace() {
        DocSpaceIssue latest = sync.portalIssue();
        if (latest != null) {
            String context = "Последний сбой синхронизации · " + latest.info.time;
            if (!latest.fileId.isEmpty()) {
                docResult(latest.info, context, "Чтение папки", this::checkSavedFolder,
                        "Проверить файл", () -> selectCheckFile(latest.fileId));
            } else docResult(latest.info, context, "Закрыть", null, "Проверить чтение", this::checkSavedFolder);
        } else checkSavedFolder();
    }

    private void checkSavedFolder() {
        work(null, "Проверяем чтение папки…", sync::checkSavedFolder,
                report -> docResult(report, "", "Готово", null, "Проверить файл", () -> selectCheckFile("")),
                error -> {
                    if (error instanceof DocSpaceIssue)
                        syncFailure((DocSpaceIssue) error, this::checkSavedFolder, false);
                    else notice("Не удалось проверить сохранённую папку.");
                });
    }

    private void selectCheckFile(String selected) {
        LinearLayout form = ui.column();
        ui.pad(form, 20, 20);
        ui.add(form, ui.text("Проверить файл", 22, ui.ink, true), 0);
        ui.add(form, ui.text("Введите ID файла из отчёта второго телефона или оставьте поле пустым. "
                + "Тогда проверим файл базы с наибольшим ID в этой папке.", 15, ui.muted, false), 12);
        EditText file = ui.field("ID файла", selected, 10);
        file.setInputType(android.text.InputType.TYPE_CLASS_NUMBER);
        ui.add(form, file, 14);
        ui.add(form, ui.text("Загрузим только начало файла. Данные и настройки не изменятся.",
                14, ui.muted, false), 8);
        LinearLayout actions = ui.row();
        ui.add(form, actions, 16);
        Dialog dialog = docWindow(form, "Проверить файл");
        ui.equal(actions, ui.button("Отмена", false, dialog::dismiss), 0);
        ui.equal(actions, ui.button("Проверить", true, () -> {
            String id = value(file);
            try { if (!id.isEmpty()) DocSpacePath.numericId(id); }
            catch (IllegalArgumentException invalid) { file.setError(invalid.getMessage()); return; }
            dialog.dismiss();
            work(null, "Проверяем скачивание…", () -> sync.checkSaved(id),
                    result -> docResult(result, "", "Другой ID", () -> selectCheckFile(""), "Готово", null),
                    error -> {
                        if (error instanceof DocSpaceIssue) {
                            DocSpaceIssue issue = (DocSpaceIssue) error;
                            docResult(issue.info, "Проверка скачивания", "Закрыть", null, "Изменить ID",
                                    () -> selectCheckFile(issue.fileId.isEmpty() ? id : issue.fileId));
                        } else notice("Не удалось проверить скачивание.");
                    });
        }), 8);
    }

    private String currentNetwork() {
        try {
            android.net.ConnectivityManager manager = getSystemService(android.net.ConnectivityManager.class);
            android.net.NetworkCapabilities network = manager.getNetworkCapabilities(manager.getActiveNetwork());
            if (network == null) return "Нет активной сети";
            String type = network.hasTransport(android.net.NetworkCapabilities.TRANSPORT_WIFI) ? "Wi-Fi"
                    : network.hasTransport(android.net.NetworkCapabilities.TRANSPORT_CELLULAR) ? "Мобильная"
                    : network.hasTransport(android.net.NetworkCapabilities.TRANSPORT_ETHERNET) ? "Ethernet" : "Другая";
            return type + (network.hasTransport(android.net.NetworkCapabilities.TRANSPORT_VPN) ? " · VPN" : "");
        } catch (RuntimeException unavailable) {
            return "Неизвестно";
        }
    }

    private void docResult(DocSpaceReport report, String context, String secondary, Runnable back,
                           String primary, Runnable next) {
        boolean success = report.success;
        String title = report.title, detail = report.detail, hint = report.hint;
        LinearLayout content = ui.column();
        ui.pad(content, 20, 20);
        int tone = success ? (ui.dark ? 0xFF75DBBC : 0xFF116C51) : (ui.dark ? 0xFFFFB598 : 0xFF9E3D18);
        TextView label = ui.text(success ? "DocSpace  ·  Проверка" : "DocSpace  ·  Ошибка", 14, tone, true);
        ui.prefix(label, success ? R.drawable.ic_check : R.drawable.ic_warning, tone, 20);
        ui.add(content, label, 0);
        ui.add(content, ui.text(title, 23, ui.ink, true), 10);
        if (!context.isEmpty()) ui.add(content, ui.text(context, 14, ui.muted, false), 6);
        TextView steps = ui.text(detail, 15, ui.ink, true);
        steps.setLineSpacing(ui.dp(4), 1);
        steps.setBackground(ui.shape(ui.surface, 12));
        ui.pad(steps, 13, 12);
        ui.add(content, steps, 14);
        ui.add(content, ui.text(hint, 15, ui.muted, false), 12);
        LinearLayout compare = panel(ui.soft, 14);
        ui.pad(compare, 13, 11);
        ui.add(compare, ui.text("Сверьте на двух устройствах", 14, ui.accent, true), 0);
        if (!report.comparison.isEmpty()) ui.add(compare, ui.text(report.comparison, 14, ui.ink, false), 5);
        String network = currentNetwork();
        ui.add(compare, ui.text("Сеть сейчас · " + network, 14, ui.ink, false), 2);
        ui.add(content, compare, 13);
        Button copy = ui.action("Скопировать отчёт", R.drawable.ic_copy, false, () -> {
            String safe = report.report(BuildConfig.VERSION_NAME, android.os.Build.VERSION.SDK_INT, network);
            try {
                getSystemService(ClipboardManager.class).setPrimaryClip(ClipData.newPlainText("Диагностика DocSpace", safe));
                notice("Отчёт скопирован");
            } catch (RuntimeException unavailable) {
                notice("Не удалось скопировать отчёт.");
            }
        });
        copy.setBackground(ui.touch(Color.TRANSPARENT, 12, 0));
        ui.add(content, copy, 6);
        TextView privacy = ui.text("Без адреса портала, ключа и его метки", 12, ui.muted, false);
        privacy.setGravity(Gravity.CENTER_HORIZONTAL);
        ui.add(content, privacy, 0);
        LinearLayout actions = ui.row();
        ui.add(content, actions, 18);
        Dialog dialog = docWindow(content, title);
        if (secondary != null) ui.equal(actions, ui.button(secondary, false, () -> {
            dialog.dismiss();
            if (back != null) back.run();
        }), 0);
        ui.equal(actions, ui.button(primary, true, () -> {
            dialog.dismiss();
            if (next != null) next.run();
        }), secondary == null ? 0 : 8);
    }

    private void syncFailure(DocSpaceIssue issue, Runnable retry, boolean first) {
        String context = first ? "Подключение сохранено. Первая синхронизация не завершена." : "";
        if (issue.needsKey()) {
            docResult(issue.info, context, "Закрыть", null, "Ввести ключ", () -> docForm(DocAction.SYNC));
        } else {
            docResult(issue.info, context, "Настройки", () -> docForm(DocAction.SYNC), "Повторить", retry);
        }
    }

    private void docForm(DocAction action) {
        android.content.SharedPreferences prefs = getPreferences(MODE_PRIVATE);
        boolean backup = action != DocAction.SYNC;
        boolean restore = action == DocAction.RESTORE;
        String oldPortal = backup ? prefs.getString("docPortal", sync.portal()) : sync.portal();
        String path = backup ? prefs.getString("docFolder", sync.folderPath()) : sync.folderPath();
        if (path.isEmpty()) path = DocSpacePath.DEFAULT;
        LinearLayout form = ui.column();
        ui.pad(form, 20, 18);
        LinearLayout heading = ui.row();
        TextView title = ui.text(action.title, 23, ui.ink, true);
        ui.prefix(title, R.drawable.ic_cloud, ui.accent, 26);
        ui.equal(heading, title, 0);
        ui.add(form, heading, 0);
        EditText portal = ui.field("https://portal.onlyoffice.com", oldPortal, 240);
        portal.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_URI);
        TextView portalError = docField(form, "Адрес портала", portal);
        EditText key = ui.field("Вставьте API-ключ", "", 8192);
        key.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_PASSWORD);
        key.setImportantForAutofill(View.IMPORTANT_FOR_AUTOFILL_NO);
        key.setSaveEnabled(false);
        TextView keyError = docField(form, "API-ключ", key);
        ui.add(form, ui.text("В DocSpace откройте «Инструменты разработчика» → «API-ключи».",
                13, ui.muted, false), 6);
        EditText target = ui.field(restore ? "ID ZIP-файла" : DocSpacePath.DEFAULT,
                restore ? prefs.getString("docFile", "") : path, restore ? 10 : DocSpacePath.MAX_LENGTH);
        if (restore) target.setInputType(InputType.TYPE_CLASS_NUMBER);
        else target.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS);
        TextView targetError = docField(form, restore ? "ID файла архива" : "Папка в DocSpace", target);
        if (!restore) {
            ui.add(form, ui.text("Путь от «Моих документов», например Склад/Коробки, или ID общей папки.",
                    13, ui.muted, false), 6);
            TextView info = ui.text("«Проверить» покажет, можно ли открыть папку. Проверка не меняет данные и настройки.",
                    14, ui.muted, false);
            info.setBackground(ui.shape(ui.surface, 12));
            ui.pad(info, 13, 12);
            ui.add(form, info, 14);
        }
        LinearLayout actions = ui.row();
        ui.add(form, actions, 16);
        Dialog dialog = docWindow(form, action.title);
        heading.addView(ui.iconButton("Закрыть", R.drawable.ic_clear, ui.muted, dialog::dismiss));
        dialog.setOnDismissListener(ignored -> key.setText(""));
        Button submit = ui.button(action.button, true, dialog::dismiss);
        Button check = ui.button(restore ? "Отмена" : "Проверить", false, dialog::dismiss);
        ui.equal(actions, check, 0);
        ui.equal(actions, submit, 8);
        View.OnClickListener request = view -> {
            boolean checking = view == check;
            portalError.setVisibility(View.GONE);
            keyError.setVisibility(View.GONE);
            targetError.setVisibility(View.GONE);
            String host = value(portal);
            DocSpace client;
            try { CloudStorage.Portal.portalAddress(host); }
            catch (IllegalArgumentException error) { fieldError(portal, portalError, error.getMessage()); return; }
            try { client = new DocSpace(host, value(key)); }
            catch (IllegalArgumentException error) { fieldError(key, keyError, error.getMessage()); return; }
            String id;
            try { id = restore ? DocSpacePath.numericId(value(target)) : DocSpacePath.parse(value(target)); }
            catch (IllegalArgumentException error) { fieldError(target, targetError, error.getMessage()); return; }
            Consumer<Exception> onFailure = error -> {
                DocSpaceIssue issue = client.issue(error);
                if (client.saved) {
                    dialog.dismiss();
                    render();
                    syncFailure(issue, this::syncNow, true);
                    return;
                }
                EditText focus = issue.needsKey() ? key : issue.status == 404
                        || error instanceof DocSpacePath.Problem || issue.step == DocSpaceIssue.Step.CREATE ? target : portal;
                docResult(issue.info, "", checking ? "Повторить" : null,
                        check::performClick, "Исправить", () -> {
                            if (issue.status == 403 || issue.status == 429) return;
                            if (issue.needsKey() || issue.status == 404 ||
                                    error instanceof DocSpacePath.Problem || error instanceof java.net.UnknownHostException) {
                                fieldError(focus, focus == key ? keyError : focus == target ? targetError : portalError, issue.title);
                                return;
                            }
                            focus.requestFocus();
                            focus.setSelection(focus.length());
                        });
            };
            if (checking) {
                work(client, "Проверяем DocSpace…", () -> client.check(id), found -> {
                    String missing = action == DocAction.SYNC ? "при подключении" : "при загрузке";
                    String context = found != null ? "" : "Недостающие папки будут созданы " + missing + ", если разрешена запись.";
                    docResult(client.success(found), context, "Назад", null, action.button, submit::performClick);
                }, onFailure);
            } else if (action == DocAction.SYNC) {
                confirmConnection(() -> work(client, "Подключаем DocSpace…", () -> {
                    sync.connectPortal(client, id);
                    client.begin(DocSpaceIssue.Step.LOCAL);
                    return sync.load();
                }, latest -> { dialog.dismiss(); reloaded(latest); }, onFailure));
            } else if (restore) {
                confirmRestore(() -> work(client, "Восстанавливаем…", () -> client.restore(id, files), result -> {
                    dialog.dismiss();
                    android.content.SharedPreferences.Editor settings = prefs.edit()
                            .putString("docPortal", host).putString("docFile", id);
                    if (!oldPortal.equals(host)) settings.remove("docFolder");
                    settings.apply();
                    restored(result);
                }, onFailure));
            } else work(client, "Загружаем в DocSpace…", () -> {
                client.begin(DocSpaceIssue.Step.EXPORT);
                File archive = backupFile();
                try { return client.upload(archive, id); }
                finally { archive.delete(); }
            }, fileId -> {
                dialog.dismiss();
                prefs.edit().putString("docPortal", host).putString("docFolder", id).putString("docFile", fileId).apply();
                new AlertDialog.Builder(this).setTitle("Копия сохранена в DocSpace")
                        .setMessage("ID файла " + fileId)
                        .setPositiveButton("Готово", null)
                        .setNeutralButton("Копировать ID", (result, which) -> getSystemService(ClipboardManager.class)
                                .setPrimaryClip(ClipData.newPlainText("ID файла DocSpace", fileId))).show();
            }, onFailure);
        };
        if (!restore) check.setOnClickListener(request);
        submit.setOnClickListener(request);
    }

    private TextView docField(LinearLayout form, String label, EditText input) {
        formField(form, label, input);
        int color = ui.dark ? 0xFFFFB598 : 0xFF9E3D18;
        TextView warning = ui.text("", 14, color, true);
        ui.prefix(warning, R.drawable.ic_warning, color, 18);
        warning.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        warning.setVisibility(View.GONE);
        ui.add(form, warning, 5);
        input.addTextChangedListener(new TextWatcher() {
            @Override public void beforeTextChanged(CharSequence value, int start, int count, int after) { }
            @Override public void onTextChanged(CharSequence value, int start, int before, int count) { }
            @Override public void afterTextChanged(Editable value) { warning.setVisibility(View.GONE); }
        });
        return warning;
    }

    private void fieldError(EditText field, TextView warning, String message) {
        warning.setText(message);
        warning.setVisibility(View.VISIBLE);
        field.requestFocus();
        field.setSelection(field.length());
    }

    private void reloaded(Inventory latest) {
        inventory = latest;
        render();
    }

    private void backups() {
        layout("Резервные копии", () -> navigate(backupParent));
        ui.add(body, ui.text("Копия включает все коробки, предметы, фотографии и ID.", 16, ui.muted, false), 2);

        LinearLayout drive = panel(ui.surface, 18);
        ui.add(drive, ui.text("Google Диск", 21, ui.ink, true), 0);
        ui.add(drive, ui.text("Выберите Диск в списке папок или отправьте ZIP через приложение Google Диск.",
                15, ui.muted, false), 5);
        ui.add(drive, ui.button("Сохранить ZIP через Файлы", true,
                () -> createDocument(InventoryFiles.ZIP, backupName(), SAVE_ZIP)), 12);
        ui.add(drive, ui.button("Отправить ZIP на Google Диск", false, this::sendToDrive), 7);
        ui.add(body, drive, 13);

        LinearLayout doc = panel(ui.surface, 18);
        ui.add(doc, ui.text("ONLYOFFICE DocSpace", 21, ui.ink, true), 0);
        ui.add(doc, ui.text("Загрузите копию на свой портал или восстановите её по ID файла.",
                15, ui.muted, false), 5);
        ui.add(doc, ui.button("Загрузить ZIP в DocSpace", true, () -> docForm(DocAction.UPLOAD)), 12);
        if (!sync.hasJournal()) ui.add(doc, ui.button("Восстановить из DocSpace", false, () -> docForm(DocAction.RESTORE)), 7);
        ui.add(body, doc, 11);

        if (!sync.hasJournal()) ui.add(body, ui.button("Восстановить из ZIP-файла", false, this::pickBackup), 13);
    }


    private void sendToDrive() {
        work("Создаём архив…", "Не удалось собрать архив", this::backupFile, archive -> {
            Uri uri = BackupShare.uri(archive);
            Intent send = new Intent(Intent.ACTION_SEND).setType(InventoryFiles.ZIP)
                    .putExtra(Intent.EXTRA_STREAM, uri)
                    .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
            send.setClipData(ClipData.newRawUri("Резервная копия", uri));
            try {
                startActivity(send.setPackage("com.google.android.apps.docs"));
            } catch (RuntimeException unavailable) {
                send.setPackage(null);
                try {
                    startActivity(Intent.createChooser(send, "Выберите Google Диск"));
                } catch (RuntimeException error) {
                    notice("Приложение Google Диск недоступно. Сохраните ZIP через Файлы.");
                }
            }
        });
    }

    private String backupName() {
        String date = new SimpleDateFormat("yyyy-MM-dd'T'HH-mm-ss", Locale.ROOT).format(new Date());
        return "Boxes-" + date + "-" + Inventory.newId().substring(0, 8) + ".zip";
    }

    private File backupFile() throws Exception {
        File[] cache = getCacheDir().listFiles();
        if (cache != null) {
            long cutoff = System.currentTimeMillis() - 3L * 24 * 60 * 60 * 1000;
            for (File file : cache) {
                if ((file.getName().startsWith("Boxes-") || file.getName().startsWith("capture-"))
                        && file.lastModified() < cutoff) file.delete();
            }
        }
        File archive = new File(getCacheDir(), backupName());
        files.writeBackup(inventory, archive);
        return archive;
    }

    private void takePhoto() {
        snapshotDraft();
        if (checkSelfPermission(Manifest.permission.CAMERA) != PackageManager.PERMISSION_GRANTED) {
            requestPermissions(new String[]{Manifest.permission.CAMERA}, CAPTURE);
            return;
        }
        File picture = new File(getCacheDir(), "capture-" + Inventory.newId() + ".jpg");
        try {
            if (!picture.createNewFile()) throw new IOException();
            captureName = picture.getName();
            Uri uri = BackupShare.uri(picture);
            Intent capture = new Intent(MediaStore.ACTION_IMAGE_CAPTURE).putExtra(MediaStore.EXTRA_OUTPUT, uri)
                    .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_GRANT_WRITE_URI_PERMISSION);
            capture.setClipData(ClipData.newRawUri("Фотография", uri));
            if (!launch(capture, CAPTURE)) {
                picture.delete();
                captureName = null;
            }
        } catch (IOException error) { notice("Не удалось создать файл фотографии."); }
    }

    @Override public void onRequestPermissionsResult(int request, String[] permissions, int[] grants) {
        super.onRequestPermissionsResult(request, permissions, grants);
        if (request != CAPTURE || itemDraft == null) return;
        if (grants.length > 0 && grants[0] == PackageManager.PERMISSION_GRANTED) takePhoto();
        else notice("Разрешите камеру или выберите фотографию из галереи.");
    }

    private void pickBackup() {
        openDocument("*/*", IMPORT);
    }

    private void openDocument(String mime, int request) {
        snapshotDraft();
        launch(new Intent(Intent.ACTION_OPEN_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE).setType(mime)
                .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION), request);
    }

    private void createDocument(String mime, String name, int request) {
        launch(new Intent(Intent.ACTION_CREATE_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE).setType(mime)
                .putExtra(Intent.EXTRA_TITLE, name).addFlags(Intent.FLAG_GRANT_WRITE_URI_PERMISSION), request);
    }

    private boolean launch(Intent intent, int request) {
        try {
            startActivityForResult(intent, request);
            return true;
        } catch (RuntimeException unavailable) {
            notice("На устройстве нет приложения для этого действия.");
            return false;
        }
    }

    @Override protected void onActivityResult(int request, int result, Intent data) {
        super.onActivityResult(request, result, data);
        if (updates.onResult(request)) return;
        if (request == CAPTURE) {
            if (captureName == null) return;
            File captured = new File(getCacheDir(), captureName);
            captureName = null;
            if (result == RESULT_OK && itemDraft != null && captured.length() > 0) {
                attach(BackupShare.uri(captured), captured);
            } else {
                captured.delete();
                if (result == RESULT_OK) notice("Камера не сохранила фотографию.");
            }
            return;
        }
        if (result != RESULT_OK || data == null) return;
        if (request == GOOGLE_AUTH) {
            try { googleAuthorized(Identity.getAuthorizationClient(this).getAuthorizationResultFromIntent(data)); }
            catch (Exception error) { notice("Не удалось завершить вход в Google."); }
            return;
        }
        if (request == SCAN) {
            String id = BoxQr.idFromCode(data.getStringExtra(ScannerActivity.CODE));
            if (id != null && inventory.find(id) != null) {
                showBox(id);
                sync.request();
            } else if (id != null && sync.connected()) {
                work("Ищем коробку в общей базе…", "Не удалось проверить общую базу", () -> {
                    sync.refresh(true);
                    return sync.load();
                }, updated -> {
                    applySnapshot(updated);
                    if (inventory.find(id) != null) showBox(id);
                    else missingBox();
                });
            } else missingBox();
            return;
        }
        Uri uri = data.getData();
        if (uri == null) return;
        switch (request) {
            case PHOTO: if (itemDraft != null) attach(uri, null); break;
            case PDF: savePdf(uri); break;
            case SAVE_ZIP: saveZip(uri); break;
            case IMPORT: confirmRestore(() -> work("Восстанавливаем…", "Не удалось открыть резервную копию",
                    () -> sync.restore(getContentResolver().openInputStream(uri)), this::restored)); break;
            default: break;
        }
    }

    private void missingBox() {
        new AlertDialog.Builder(this).setTitle("Коробка не найдена")
                .setMessage("Проверьте, что на этом телефоне подключена та же общая база, где создали коробку.")
                .setPositiveButton("Понятно", null).show();
    }

    private void attach(Uri uri, File captured) {
        work("Добавляем фотографию…", "Не удалось открыть фотографию", () -> {
            try { return files.addPhoto(getContentResolver(), uri); }
            finally { if (captured != null) captured.delete(); }
        }, this::changePhoto);
    }

    private void savePdf(Uri uri) {
        Inventory.Box box = inventory.find(exportBoxId);
        exportBoxId = null;
        if (box == null) return;
        work("Сохраняем PDF…", "Не удалось сохранить PDF", () -> {
            try (OutputStream output = destination(uri)) { BoxQr.writePdf(box, output); }
            return true;
        }, done -> notice("PDF-этикетка сохранена."));
    }

    private void saveZip(Uri uri) {
        work("Сохраняем архив…", "Не удалось сохранить ZIP", () -> {
            File archive = backupFile();
            try (FileInputStream input = new FileInputStream(archive); OutputStream output = destination(uri)) {
                InventoryFiles.transfer(input, output, InventoryFiles.MAX_ARCHIVE + 1024 * 1024);
            } finally { archive.delete(); }
            return true;
        }, done -> notice("Резервная копия сохранена."));
    }

    private OutputStream destination(Uri uri) throws IOException {
        OutputStream output = getContentResolver().openOutputStream(uri, "wt");
        if (output == null) throw new IOException();
        return output;
    }

    private void confirmRestore(Runnable action) {
        new AlertDialog.Builder(this).setTitle("Восстановить резервную копию?")
                .setMessage("Коробки и фотографии на этом устройстве будут заменены содержимым копии.")
                .setNegativeButton("Отмена", null).setPositiveButton("Восстановить", (dialog, button) -> action.run()).show();
    }

    private void restored(Inventory result) {
        inventory = result;
        files.sweep(result);
        boxId = null;
        search = "";
        navigate("catalog");
        notice("Коробки и фотографии восстановлены.");
    }

    private <T> void work(String progress, String failed, Callable<T> operation, Consumer<T> success) {
        work(null, progress, operation, success, error -> {
            if (error instanceof DocSpaceIssue) {
                syncFailure((DocSpaceIssue) error, () -> work(progress, failed, operation, success), false);
                return;
            }
            String feedback = error instanceof CloudStorage.HttpError
                    ? " Проверьте доступ к хранилищу. " + error.getMessage() + "." : "";
            notice(failed + "." + feedback);
        });
    }

    private <T> void work(DocSpace client, String progress, Callable<T> operation, Consumer<T> success, Consumer<Exception> failure) {
        if (busy) return;
        hideKeyboard();
        busy = true;
        AlertDialog waiting = new AlertDialog.Builder(this).setMessage(progress).setCancelable(false).show();
        if (client != null) {
            waiting.getWindow().setBackgroundDrawable(ui.shape(ui.paper, 20));
            client.progress = message -> runOnUiThread(() -> {
                if (waiting.isShowing()) waiting.setMessage(message);
            });
        }
        IO.execute(() -> {
            try {
                T result = operation.call();
                runOnUiThread(() -> {
                    if (isDestroyed() || isFinishing()) return;
                    waiting.dismiss();
                    busy = false;
                    success.accept(result);
                    refreshScreen();
                });
            } catch (Exception error) {
                runOnUiThread(() -> {
                    if (isDestroyed() || isFinishing()) return;
                    waiting.dismiss();
                    busy = false;
                    failure.accept(error);
                    refreshScreen();
                });
            }
        });
    }

    private static String value(EditText input) { return input.getText().toString().trim(); }
    private void notice(String message) { Toast.makeText(this, message, Toast.LENGTH_LONG).show(); }
    private void hideKeyboard() {
        View focus = getCurrentFocus();
        if (focus != null) getSystemService(InputMethodManager.class).hideSoftInputFromWindow(focus.getWindowToken(), 0);
    }
}
