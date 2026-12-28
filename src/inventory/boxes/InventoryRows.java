package inventory.boxes;

import android.view.View;
import android.widget.LinearLayout;
import android.widget.ScrollView;

import java.util.ArrayList;
import java.util.Arrays;
import java.util.HashMap;
import java.util.Map;
import java.util.function.Supplier;

/** Reconcile the children of a list directly inside the scrollable page body. */
final class InventoryRows {
    private static final class Contents {
        final String id;
        final Object[] fields;

        Contents(String id, Object[] fields) {
            this.id = id;
            this.fields = fields;
        }
    }

    private final Map<String, View> previous = new HashMap<>();
    private final ArrayList<View> next = new ArrayList<>();
    private final LinearLayout list;
    private final ScrollView page;
    private final int oldY;
    private View anchor;
    private int anchorTop = Integer.MAX_VALUE;

    InventoryRows(LinearLayout list, ScrollView page) {
        this.list = list;
        this.page = page;
        oldY = page.getScrollY();
        for (int i = 0; i < list.getChildCount(); i++) {
            View child = list.getChildAt(i);
            previous.put(((Contents) child.getTag()).id, child);
        }
    }

    void add(String id, int margin, Supplier<View> create, Object... fields) {
        View old = previous.get(id);
        View row = old;
        if (row == null || !Arrays.equals(((Contents) row.getTag()).fields, fields)) {
            row = create.get();
            row.setTag(new Contents(id, fields));
            LinearLayout.LayoutParams placement = new LinearLayout.LayoutParams(-1, -2);
            placement.topMargin = margin;
            row.setLayoutParams(placement);
        } else {
            previous.remove(id);
            LinearLayout.LayoutParams placement = (LinearLayout.LayoutParams) row.getLayoutParams();
            if (placement.topMargin != margin) {
                placement.topMargin = margin;
                row.setLayoutParams(placement);
            }
        }
        next.add(row);
        // Prefer the first surviving visible row, even when it moved or was just rebound.
        if (old != null && oldY > 0 && oldY >= list.getTop()) {
            int top = list.getTop() + old.getTop();
            if (top < anchorTop && top < oldY + page.getHeight() && top + old.getHeight() > oldY) {
                anchor = row;
                anchorTop = top;
            }
        }
    }

    void finish() {
        // Remove stale rows first so replacing a single entry doesn't detach all rows below it.
        for (int i = list.getChildCount() - 1; i >= 0; i--) {
            if (previous.containsKey(((Contents) list.getChildAt(i).getTag()).id)) list.removeViewAt(i);
        }
        for (int i = 0; i < next.size(); i++) {
            View row = next.get(i);
            if (row == list.getChildAt(i)) continue;
            if (row.getParent() == list) list.removeView(row);
            list.addView(row, i);
        }
        if (anchor == null || !page.isLayoutRequested()) return;
        // Adjust before the first draw so the old position never flashes on screen.
        page.addOnLayoutChangeListener(new View.OnLayoutChangeListener() {
            @Override public void onLayoutChange(View view, int l, int t, int r, int b, int ol, int ot, int or, int ob) {
                page.removeOnLayoutChangeListener(this);
                if (anchor.getParent() == list) page.scrollTo(0, oldY + list.getTop() + anchor.getTop() - anchorTop);
            }
        });
    }
}
