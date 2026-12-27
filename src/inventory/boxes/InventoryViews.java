package inventory.boxes;

import android.app.Activity;
import android.content.res.ColorStateList;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.Drawable;
import android.graphics.drawable.GradientDrawable;
import android.graphics.drawable.RippleDrawable;
import android.graphics.drawable.StateListDrawable;
import android.text.InputFilter;
import android.text.InputType;
import android.text.TextUtils;
import android.view.Gravity;
import android.view.View;
import android.widget.Button;
import android.widget.EditText;
import android.widget.ImageButton;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.TextView;

/** Screen-local palette. A recreated activity gets its own colours, including dialogs. */
final class InventoryViews {
    final int paper, surface, ink, muted, accent, onAccent, soft, line;
    final boolean dark;
    private final Activity activity;

    InventoryViews(Activity activity, boolean dark) {
        this.activity = activity;
        this.dark = dark;
        paper = dark ? 0xFF161624 : 0xFFF5F5FA;
        surface = dark ? 0xFF1E1F31 : Color.WHITE;
        ink = dark ? 0xFFF3F1FC : 0xFF242239;
        muted = dark ? 0xFFB4B1CA : 0xFF625E76;
        accent = dark ? 0xFFB8A9FF : 0xFF5443B8;
        onAccent = dark ? 0xFF20163E : Color.WHITE;
        soft = dark ? 0xFF35305C : 0xFFEEEAFC;
        line = dark ? 0xFF373951 : 0xFFE2DFEA;
    }

    int dp(int size) { return Math.round(size * activity.getResources().getDisplayMetrics().density); }

    LinearLayout column() {
        LinearLayout layout = new LinearLayout(activity);
        layout.setOrientation(LinearLayout.VERTICAL);
        return layout;
    }

    LinearLayout row() {
        LinearLayout layout = new LinearLayout(activity);
        layout.setGravity(Gravity.CENTER_VERTICAL);
        return layout;
    }

    TextView text(String value, int size, int color, boolean bold) {
        TextView text = new TextView(activity);
        text.setText(value);
        text.setTextSize(size);
        text.setTextColor(color);
        if (bold) {
            text.setTypeface(size >= 20 ? Typeface.DEFAULT_BOLD : Typeface.create("sans-serif-medium", Typeface.NORMAL));
            text.setLetterSpacing(size >= 20 ? -.022f : 0);
        }
        return text;
    }

    TextView shortText(String value, int size, int color, boolean bold) {
        TextView text = text(value, size, color, bold);
        text.setMaxLines(1);
        text.setEllipsize(TextUtils.TruncateAt.END);
        return text;
    }

    GradientDrawable shape(int color, int radius) {
        GradientDrawable background = new GradientDrawable();
        background.setColor(color);
        background.setCornerRadius(dp(radius));
        return background;
    }

    GradientDrawable banner() {
        GradientDrawable background = new GradientDrawable(GradientDrawable.Orientation.TL_BR,
                dark ? new int[]{0xFF413881, 0xFF5542AE} : new int[]{0xFF4F41B1, 0xFF7360DC});
        background.setCornerRadius(dp(20));
        return background;
    }

    RippleDrawable touch(int color, int radius, int stroke) {
        GradientDrawable fill = shape(color, radius);
        if (stroke != 0) fill.setStroke(dp(1), stroke);
        return new RippleDrawable(ColorStateList.valueOf(dark ? 0x38C3B9FF : 0x265443B8),
                fill, shape(Color.WHITE, radius));
    }

    Drawable icon(int res, int color, int size) {
        Drawable drawable = activity.getDrawable(res).mutate();
        drawable.setTint(color);
        drawable.setBounds(0, 0, dp(size), dp(size));
        return drawable;
    }

    void prefix(TextView label, int res, int color, int size) {
        label.setCompoundDrawablesRelative(icon(res, color, size), null, null, null);
        label.setCompoundDrawablePadding(dp(6));
        label.setGravity(label.getGravity() | Gravity.CENTER_VERTICAL);
    }

    ImageButton iconButton(String description, int res, int color, Runnable action) {
        ImageButton button = new ImageButton(activity);
        button.setContentDescription(description);
        button.setImageDrawable(icon(res, color, 24));
        button.setScaleType(ImageView.ScaleType.CENTER);
        button.setMinimumWidth(dp(48));
        button.setMinimumHeight(dp(48));
        button.setPadding(0, 0, 0, 0);
        button.setBackground(touch(Color.TRANSPARENT, 24, 0));
        button.setOnClickListener(v -> action.run());
        button.setTooltipText(description);
        return button;
    }

    Button button(String label, boolean primary, Runnable click) {
        Button button = new Button(activity);
        button.setAllCaps(false);
        button.setText(label);
        button.setTextSize(15);
        button.setTextColor(primary ? onAccent : accent);
        button.setTypeface(Typeface.create("sans-serif-medium", Typeface.NORMAL));
        button.setLetterSpacing(0);
        button.setMinWidth(0);
        button.setMinimumWidth(0);
        button.setMinHeight(dp(50));
        button.setMinimumHeight(dp(50));
        button.setPadding(dp(10), dp(9), dp(10), dp(9));
        button.setStateListAnimator(null);
        button.setBackground(touch(primary ? accent : soft, 14, 0));
        button.setOnClickListener(view -> click.run());
        return button;
    }

    Button action(String label, int res, boolean primary, Runnable click) {
        Button button = button(label, primary, click);
        prefix(button, res, primary ? onAccent : accent, 20);
        return button;
    }

    EditText field(String hint, String value, int maxLength) {
        EditText input = new EditText(activity);
        input.setSingleLine(true);
        input.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_CAP_SENTENCES);
        input.setTextColor(ink);
        input.setHintTextColor(muted);
        input.setTextSize(16);
        input.setPadding(dp(14), dp(11), dp(14), dp(11));
        input.setMinHeight(dp(50));
        GradientDrawable active = shape(surface, 14);
        active.setStroke(dp(2), accent);
        GradientDrawable idle = shape(surface, 14);
        idle.setStroke(dp(1), line);
        StateListDrawable outline = new StateListDrawable();
        outline.addState(new int[]{android.R.attr.state_focused}, active);
        outline.addState(new int[]{}, idle);
        input.setBackground(outline);
        input.setFilters(new InputFilter[]{new InputFilter.LengthFilter(maxLength)});
        input.setHint(hint);
        input.setText(value);
        return input;
    }

    void add(LinearLayout parent, View child, int top) {
        LinearLayout.LayoutParams placement = new LinearLayout.LayoutParams(-1, -2);
        placement.topMargin = dp(top);
        parent.addView(child, placement);
    }

    void equal(LinearLayout parent, View child, int left) {
        LinearLayout.LayoutParams placement = new LinearLayout.LayoutParams(0, -2, 1);
        placement.leftMargin = dp(left);
        parent.addView(child, placement);
    }

    void pad(View view, int horizontal, int vertical) {
        view.setPadding(dp(horizontal), dp(vertical), dp(horizontal), dp(vertical));
    }
}
