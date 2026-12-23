package org.vela.app;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.Context;
import android.content.Intent;
import android.content.res.ColorStateList;
import android.content.res.Configuration;
import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.PixelFormat;
import android.graphics.Typeface;
import android.graphics.drawable.ColorDrawable;
import android.graphics.drawable.Drawable;
import android.graphics.drawable.GradientDrawable;
import android.graphics.drawable.RippleDrawable;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.text.Editable;
import android.text.InputType;
import android.text.TextUtils;
import android.text.TextWatcher;
import android.util.Base64;
import android.util.Log;
import android.util.SparseArray;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.KeyEvent;
import android.view.View;
import android.view.ViewGroup;
import android.view.WindowInsets;
import android.view.accessibility.AccessibilityNodeInfo;
import android.view.inputmethod.EditorInfo;
import android.view.inputmethod.InputMethodManager;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.EditText;
import android.widget.FrameLayout;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ProgressBar;
import android.widget.ScrollView;
import android.widget.TextView;
import android.window.OnBackInvokedCallback;
import android.window.OnBackInvokedDispatcher;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.charset.Charset;
import java.util.ArrayList;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.ScheduledExecutorService;
import java.util.concurrent.ScheduledFuture;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicBoolean;

/** Shows an application of vela.core.app with the widgets of Android. AndroidHost.cs has the other half. */
public final class VelaActivity extends Activity {
    static { System.loadLibrary("app"); }

    private static native byte[] start(byte[] directory);
    private static native byte[] handle(int id, int kind, byte[] text, int number);
    private static native byte[] back();
    private static native byte[] runWork();
    private static native byte[] next();
    private static native void respond(int request, int status, byte[] body);
    private static native void setOnline(int isOnline);

    // The numbers of ViewKind, ViewStyle, ViewEvent and PatchOperation in Vela.App.Runtime.
    private static final int COLUMN = 1, ROW = 2, CARD = 3, SCREEN = 4, HEADING = 5, TEXT = 6, BUTTON = 7, INPUT = 8, CHECK = 9,
        SELECT = 10, IMAGE = 11, LINK = 12, DIVIDER = 13, PROGRESS = 14;
    private static final int PRIMARY = 1, DANGER = 2, MUTED = 4, GROW = 8, DISABLED = 16, PASSWORD = 32, NUMBER = 64, EMAIL = 128, MULTILINE = 256, HAS_ACTION = 512;
    private static final int ACTION_EVENT = 1, TEXT_EVENT = 2, NUMBER_EVENT = 3;
    private static final int MAX_RESPONSE = 64 * 1024 * 1024;
    private static final String TAG = "Vela";
    private static final Charset UTF_8 = Charset.forName("UTF-8");
    private static final byte[] NOTHING = new byte[0];

    private static final Handler MAIN = new Handler(Looper.getMainLooper());
    private static final ExecutorService BACKGROUND = Executors.newCachedThreadPool(work -> daemon(work, "vela-io"));
    // The timers have their own thread, because slow requests can keep any number of the others busy.
    private static final ScheduledExecutorService TIMER = Executors.newSingleThreadScheduledExecutor(work -> daemon(work, "vela-timer"));
    /** The activity on the screen. Android can create another one in the same process, where the program goes on. */
    private static VelaActivity current;
    private static boolean isStarted;

    private final SparseArray<Part> parts = new SparseArray<>();
    private FrameLayout root;
    private ScrollView scroll;
    private boolean isApplying;
    private boolean canGoBack;
    private OnBackInvokedCallback backCallback;
    private float density;
    private int surface, line, control, ink, quiet, danger, onDanger, accent, onAccent, accentText;

    /** The widgets of one view. */
    private static final class Part {
        int id, kind, style, number;
        View node;
        TextView label;
        View input;
        View back;
        ImageView image;
        ViewGroup content;
        String[] options = new String[0];
        String address = "";
    }

    @Override protected void onCreate(Bundle saved) {
        super.onCreate(saved);
        current = this;
        density = getResources().getDisplayMetrics().density;
        boolean isDark = (getResources().getConfiguration().uiMode & Configuration.UI_MODE_NIGHT_MASK) == Configuration.UI_MODE_NIGHT_YES;
        surface = isDark ? 0xff191e26 : 0xffffffff;
        line = isDark ? 0xff303744 : 0xffd5d9e0;
        control = isDark ? 0xff7d8799 : 0xff7c8595;
        ink = isDark ? 0xffeceff4 : 0xff171b22;
        quiet = isDark ? 0xffa3adbd : 0xff566072;
        danger = isDark ? 0xffff8a80 : 0xffb3261e;
        onDanger = isDark ? 0xff2b0704 : 0xffffffff;
        accent = Color.parseColor("__COLOR__");
        onAccent = Color.parseColor("__ON_COLOR__");
        accentText = Color.parseColor(isDark ? "__DARK_ACCENT__" : "__LIGHT_ACCENT__");

        root = new Page(this, px(640));
        scroll = new ScrollView(this);
        scroll.setFillViewport(true);
        scroll.setClipToPadding(false);
        scroll.setScrollBarStyle(View.SCROLLBARS_OUTSIDE_OVERLAY);
        // Before Android 15 the window can stay between the bars, and then nothing calls keepClear.
        scroll.setPadding(px(16), px(16), px(16), px(24));
        scroll.addView(root, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
        FrameLayout frame = new FrameLayout(this);
        frame.addView(scroll);
        // Otherwise an old Android gives the focus to the first box and opens the keyboard.
        frame.setFocusableInTouchMode(true);
        if (Build.VERSION.SDK_INT >= 26) frame.setDefaultFocusHighlightEnabled(false);
        frame.setOnApplyWindowInsetsListener((view, insets) -> {
            keepClear(view, insets);
            return insets;
        });
        setContentView(frame);
        Part outer = new Part();
        outer.node = outer.content = root;
        parts.put(0, outer);

        show(start(getFilesDir().getAbsolutePath().getBytes(UTF_8)));
        if (!isStarted) {
            isStarted = true;
            listen(getApplicationContext());
        }
    }

    @Override protected void onDestroy() {
        if (current == this) current = null;
        super.onDestroy();
    }

    /**
     * The bars of the system and the keyboard cover the edges of the screen. The page moves under the lower bar only,
     * and the keyboard makes it shorter, because only then does it move the box that has the focus into view.
     */
    @SuppressWarnings("deprecation")
    private void keepClear(View frame, WindowInsets insets) {
        if (Build.VERSION.SDK_INT >= 30) {
            android.graphics.Insets bars = insets.getInsets(WindowInsets.Type.systemBars() | WindowInsets.Type.displayCutout());
            int keyboard = insets.getInsets(WindowInsets.Type.ime()).bottom;
            frame.setPadding(bars.left, bars.top, bars.right, keyboard);
            scroll.setPadding(px(16), px(16), px(16), px(24) + (keyboard > 0 ? 0 : bars.bottom));
        } else {
            frame.setPadding(insets.getSystemWindowInsetLeft(), insets.getSystemWindowInsetTop(), insets.getSystemWindowInsetRight(), insets.getSystemWindowInsetBottom());
        }
    }

    // ---- What the user does ----

    private void send(int id, int kind, String text, int number) {
        if (isApplying) return;
        try {
            show(handle(id, kind, text.getBytes(UTF_8), number));
        } catch (RuntimeException error) {
            // An error in one action must not close the application.
            Log.e(TAG, String.valueOf(error.getMessage()));
        }
    }

    private boolean goBack() {
        try {
            byte[] screen = back();
            show(screen);
            return screen != null;
        } catch (RuntimeException error) {
            Log.e(TAG, String.valueOf(error.getMessage()));
            return true;
        }
    }

    @SuppressWarnings("deprecation")
    @Override public void onBackPressed() {
        if (!goBack()) super.onBackPressed();
    }

    /** Android shows where the gesture leads, so it has to know beforehand whether the application goes back by itself. */
    private void setCanGoBack(boolean value) {
        if (value == canGoBack) return;
        canGoBack = value;
        if (Build.VERSION.SDK_INT < 33) return;
        if (backCallback == null) backCallback = this::goBack;
        if (value) getOnBackInvokedDispatcher().registerOnBackInvokedCallback(OnBackInvokedDispatcher.PRIORITY_DEFAULT, backCallback);
        else getOnBackInvokedDispatcher().unregisterOnBackInvokedCallback(backCallback);
    }

    // ---- What the program changes ----

    private void show(byte[] screen) {
        if (screen == null) return;
        View focused = getCurrentFocus();
        CharSequence before = getTitle();
        isApplying = true;
        try {
            apply(ByteBuffer.wrap(screen, 1, screen.length - 1).order(ByteOrder.LITTLE_ENDIAN), screen);
        } finally {
            isApplying = false;
        }
        setCanGoBack(screen[0] != 0);
        if (focused instanceof EditText && !focused.isAttachedToWindow()) {
            ((InputMethodManager) getSystemService(INPUT_METHOD_SERVICE)).hideSoftInputFromWindow(scroll.getWindowToken(), 0);
        }
        TextView title = findTitle(root);
        if (title != null && !TextUtils.equals(before, title.getText())) {
            setTitle(title.getText());
            scroll.scrollTo(0, 0);
            title.performAccessibilityAction(AccessibilityNodeInfo.ACTION_ACCESSIBILITY_FOCUS, null);
        }
    }

    private static TextView findTitle(ViewGroup group) {
        for (int index = 0; index < group.getChildCount(); index++) {
            Object tag = group.getChildAt(index).getTag();
            if (!(tag instanceof Part)) continue;
            Part part = (Part) tag;
            if (part.kind == SCREEN) return part.label;
            TextView inner = part.content == null ? null : findTitle(part.content);
            if (inner != null) return inner;
        }
        return null;
    }

    private static String text(ByteBuffer patch, byte[] bytes) {
        int length = patch.getInt();
        String text = new String(bytes, patch.arrayOffset() + patch.position(), length, UTF_8);
        patch.position(patch.position() + length);
        return text;
    }

    private void apply(ByteBuffer patch, byte[] bytes) {
        while (patch.hasRemaining()) {
            int operation = patch.get();
            int id = patch.getInt();
            if (operation == 1) {
                parts.put(id, create(id, patch.get()));
                continue;
            }
            Part part = parts.get(id);
            switch (operation) {
                case 2: setText(part, text(patch, bytes)); break;
                case 3: setValue(part, text(patch, bytes)); break;
                case 4: setNumber(part, patch.getInt()); break;
                case 5: setStyle(part, patch.getInt()); break;
                case 6: {
                    part.options = new String[patch.getInt()];
                    for (int index = 0; index < part.options.length; index++) part.options[index] = text(patch, bytes);
                    setNumber(part, -1);
                    break;
                }
                case 7: {
                    Part child = parts.get(patch.getInt());
                    part.content.addView(child.node, patch.getInt(), layout(part, child));
                    break;
                }
                case 8: ((ViewGroup) part.node.getParent()).removeView(part.node); break;
                case 9:
                    ((ViewGroup) part.node.getParent()).removeView(part.node);
                    forget(part);
                    break;
                default: throw new IllegalStateException("Unknown operation " + operation);
            }
        }
    }

    private void forget(Part part) {
        parts.remove(part.id);
        if (part.content == null) return;
        for (int index = 0; index < part.content.getChildCount(); index++) forget((Part) part.content.getChildAt(index).getTag());
    }

    private ViewGroup.LayoutParams layout(Part parent, Part child) {
        if (parent.kind == ROW) return new ViewGroup.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        boolean isNarrow = child.kind == IMAGE || child.kind == LINK;
        int width = isNarrow ? ViewGroup.LayoutParams.WRAP_CONTENT : ViewGroup.LayoutParams.MATCH_PARENT;
        if (parent.id == 0) return new FrameLayout.LayoutParams(width, ViewGroup.LayoutParams.WRAP_CONTENT);
        // A view without content takes all the height that it gets.
        LinearLayout.LayoutParams place = new LinearLayout.LayoutParams(width, child.kind == DIVIDER ? px(1) : ViewGroup.LayoutParams.WRAP_CONTENT);
        // The image of the box has a margin of its own, which would put it to the right of the other controls.
        if (child.kind == CHECK) place.setMarginStart(px(-6));
        return place;
    }

    private Part create(int id, int kind) {
        Part part = new Part();
        part.id = id;
        part.kind = kind;
        switch (kind) {
            case COLUMN: part.node = part.content = column(14); break;
            case ROW: part.node = part.content = new Row(this, px(10), px(160)); break;
            case CARD:
                part.node = part.content = column(12);
                part.node.setBackground(shape(surface, line, 14));
                part.node.setPadding(px(16), px(16), px(16), px(16));
                break;
            case SCREEN: createScreen(part); break;
            case HEADING:
                part.node = part.label = label(18, ink);
                part.label.setTypeface(Typeface.DEFAULT_BOLD);
                part.label.setPadding(0, px(6), 0, 0);
                if (Build.VERSION.SDK_INT >= 28) part.label.setAccessibilityHeading(true);
                break;
            case TEXT:
                part.node = part.label = label(16, ink);
                part.label.setLineSpacing(0, 1.15f);
                break;
            case BUTTON: createButton(part); break;
            case INPUT: createInput(part); break;
            case CHECK: createCheck(part); break;
            case SELECT: createSelect(part); break;
            case IMAGE: createImage(part); break;
            case LINK:
                part.node = part.label = label(16, accentText);
                part.label.setPaintFlags(part.label.getPaintFlags() | Paint.UNDERLINE_TEXT_FLAG);
                part.label.setMinHeight(px(44));
                part.label.setGravity(Gravity.CENTER_VERTICAL);
                part.label.setOnClickListener(view -> open(part.address));
                // An address that is not safe does not arrive here.
                part.label.setEnabled(false);
                part.label.setTextColor(new ColorStateList(new int[][] { { android.R.attr.state_enabled }, { } }, new int[] { accentText, quiet }));
                break;
            case DIVIDER: {
                View divider = new View(this);
                divider.setBackgroundColor(line);
                divider.setMinimumHeight(px(1));
                part.node = divider;
                break;
            }
            case PROGRESS: {
                ProgressBar bar = new ProgressBar(this, null, android.R.attr.progressBarStyleHorizontal);
                bar.setMax(100);
                bar.setProgressTintList(ColorStateList.valueOf(accent));
                bar.setIndeterminateTintList(ColorStateList.valueOf(accent));
                bar.setProgressBackgroundTintList(ColorStateList.valueOf(control));
                part.node = bar;
                break;
            }
            default:
                part.node = new View(this);
                part.node.setVisibility(View.GONE);
                break;
        }
        part.node.setTag(part);
        return part;
    }

    private void createScreen(Part part) {
        part.label = label(26, ink);
        part.label.setTypeface(Typeface.DEFAULT_BOLD);
        if (Build.VERSION.SDK_INT >= 28) part.label.setAccessibilityHeading(true);
        ImageView back = new ImageView(this);
        back.setImageDrawable(new Arrow(ink, density, false));
        back.setScaleType(ImageView.ScaleType.CENTER);
        back.setContentDescription("__BACK__");
        back.setBackground(new RippleDrawable(ColorStateList.valueOf(line), null, shape(Color.WHITE, 0, 22)));
        back.setOnClickListener(view -> send(part.id, ACTION_EVENT, "", 0));
        back.setVisibility(View.GONE);
        part.back = back;
        LinearLayout bar = new LinearLayout(this);
        bar.setGravity(Gravity.CENTER_VERTICAL);
        bar.setMinimumHeight(px(44));
        LinearLayout.LayoutParams start = new LinearLayout.LayoutParams(px(44), px(44));
        start.setMarginStart(px(-10));
        start.setMarginEnd(px(2));
        bar.addView(back, start);
        bar.addView(part.label, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1));
        LinearLayout screen = column(16);
        part.content = column(14);
        screen.addView(bar);
        screen.addView(part.content);
        part.node = screen;
    }

    private void createButton(Part part) {
        Button button = new Button(this);
        button.setAllCaps(false);
        button.setTextSize(TypedValue.COMPLEX_UNIT_SP, 16);
        button.setStateListAnimator(null);
        button.setMinHeight(px(44));
        button.setMinimumHeight(px(44));
        button.setMinWidth(px(44));
        button.setMinimumWidth(px(44));
        button.setOnClickListener(view -> send(part.id, ACTION_EVENT, "", 0));
        part.node = part.label = button;
        part.input = button;
        paintButton(part);
    }

    private void paintButton(Part part) {
        boolean isPrimary = (part.style & PRIMARY) != 0, isDanger = (part.style & DANGER) != 0, isMuted = (part.style & MUTED) != 0;
        int fill = isPrimary ? isDanger ? danger : accent : isMuted ? 0 : surface;
        int text = isPrimary ? isDanger ? onDanger : onAccent : isDanger ? danger : isMuted ? accentText : ink;
        part.label.setTextColor(text);
        part.label.setBackground(new RippleDrawable(ColorStateList.valueOf((text & 0xffffff) | 0x33000000),
            shape(fill, isPrimary || isMuted ? 0 : line, 10), shape(Color.WHITE, 0, 10)));
        part.label.setPadding(px(16), px(8), px(16), px(8));
    }

    private void createInput(Part part) {
        EditText box = new EditText(this);
        box.setTextSize(TypedValue.COMPLEX_UNIT_SP, 16);
        box.setTextColor(ink);
        box.setBackground(shape(surface, control, 10));
        box.setPadding(px(12), px(10), px(12), px(10));
        box.setMinHeight(px(44));
        box.setInputType(inputType(0));
        box.setSingleLine(true);
        box.addTextChangedListener(new TextWatcher() {
            @Override public void beforeTextChanged(CharSequence text, int start, int count, int after) { }
            @Override public void onTextChanged(CharSequence text, int start, int before, int count) { }
            @Override public void afterTextChanged(Editable text) { send(part.id, TEXT_EVENT, text.toString(), 0); }
        });
        box.setOnEditorActionListener((view, action, event) -> {
            boolean isMultiline = (part.style & MULTILINE) != 0;
            if ((part.style & HAS_ACTION) == 0 || (isMultiline && (event == null || !event.isCtrlPressed()))) return false;
            // A real keyboard sends this once for each half of the key.
            if (event == null || event.getAction() == KeyEvent.ACTION_DOWN) send(part.id, ACTION_EVENT, "", 0);
            return true;
        });
        box.setOnFocusChangeListener((view, isFocused) -> view.setBackground(shape(surface, isFocused ? accentText : control, 10, isFocused ? 2 : 1)));
        labeled(part, box);
    }

    private void labeled(Part part, View input) {
        LinearLayout node = column(4);
        part.label = label(14, quiet);
        part.label.setVisibility(View.GONE);
        part.input = input;
        input.setId(View.generateViewId());
        // In a row a box is as wide as its text, which is nothing when it is empty.
        input.setMinimumWidth(px(160));
        ((TextView) input).setMinWidth(px(160));
        part.label.setLabelFor(input.getId());
        node.addView(part.label);
        node.addView(input, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
        part.node = node;
    }

    private void createCheck(Part part) {
        CheckBox box = new CheckBox(this);
        box.setTextSize(TypedValue.COMPLEX_UNIT_SP, 16);
        box.setTextColor(ink);
        box.setMinHeight(px(44));
        box.setButtonTintList(new ColorStateList(new int[][] { { android.R.attr.state_checked }, { } }, new int[] { accentText, control }));
        box.setOnCheckedChangeListener((view, isChecked) -> send(part.id, NUMBER_EVENT, "", isChecked ? 1 : 0));
        part.node = part.label = box;
        part.input = box;
    }

    private void createSelect(Part part) {
        TextView box = label(16, ink);
        box.setBackground(new RippleDrawable(ColorStateList.valueOf(line), shape(surface, control, 10), null));
        box.setPadding(px(12), px(10), px(12), px(10));
        box.setMinHeight(px(44));
        box.setGravity(Gravity.CENTER_VERTICAL);
        box.setCompoundDrawablesRelativeWithIntrinsicBounds(null, null, new Arrow(quiet, density, true), null);
        box.setFocusable(true);
        // The dialog of the system keeps the choice clear with any number of options.
        box.setOnClickListener(view -> new AlertDialog.Builder(this).setTitle(part.label.getText())
            .setSingleChoiceItems(part.options, part.number, (dialog, index) -> {
                dialog.dismiss();
                if (index != part.number) {
                    setNumber(part, index);
                    send(part.id, NUMBER_EVENT, "", index);
                }
            }).show());
        labeled(part, box);
    }

    private void createImage(Part part) {
        FrameLayout node = new FrameLayout(this);
        part.label = label(14, quiet);
        part.image = new ImageView(this);
        part.image.setAdjustViewBounds(true);
        part.image.setImportantForAccessibility(View.IMPORTANT_FOR_ACCESSIBILITY_NO);
        node.addView(part.label);
        node.addView(part.image, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT));
        part.node = node;
    }

    private void setText(Part part, String text) {
        if (part.label == null) return;
        part.label.setText(text);
        if (part.kind == INPUT || part.kind == SELECT) part.label.setVisibility(text.isEmpty() ? View.GONE : View.VISIBLE);
        if (part.kind == SELECT) describe(part);
        if (part.kind == IMAGE) part.node.setContentDescription(text);
    }

    private void setValue(Part part, String value) {
        if (part.kind == INPUT) {
            EditText box = (EditText) part.input;
            if (box.getText().toString().equals(value)) return;
            int end = box.getSelectionEnd();
            boolean wasAtEnd = end == box.length();
            box.setText(value);
            box.setSelection(wasAtEnd ? box.length() : Math.min(Math.max(end, 0), box.length()));
            return;
        }
        part.address = value;
        if (part.kind == LINK) part.node.setEnabled(!value.isEmpty());
        if (part.kind != IMAGE) return;
        part.image.setImageDrawable(null);
        part.label.setVisibility(View.VISIBLE);
        if (!value.isEmpty()) BACKGROUND.execute(() -> loadImage(part, value));
    }

    private void setNumber(Part part, int number) {
        part.number = number;
        if (part.kind == CHECK) ((CheckBox) part.input).setChecked(number != 0);
        else if (part.kind == SELECT) {
            ((TextView) part.input).setText(number >= 0 && number < part.options.length ? part.options[number] : "");
            describe(part);
        } else {
            ProgressBar bar = (ProgressBar) part.node;
            bar.setIndeterminate(number < 0);
            bar.setProgress(Math.max(number, 0));
        }
    }

    private static void describe(Part part) {
        part.input.setContentDescription(part.label.getText() + ", " + ((TextView) part.input).getText());
    }

    private static int inputType(int style) {
        if ((style & MULTILINE) != 0) return InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_CAP_SENTENCES | InputType.TYPE_TEXT_FLAG_MULTI_LINE;
        if ((style & PASSWORD) != 0) return InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_PASSWORD;
        if ((style & EMAIL) != 0) return InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_EMAIL_ADDRESS;
        if ((style & NUMBER) != 0) return InputType.TYPE_CLASS_NUMBER | InputType.TYPE_NUMBER_FLAG_DECIMAL | InputType.TYPE_NUMBER_FLAG_SIGNED;
        return InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_CAP_SENTENCES;
    }

    private void setStyle(Part part, int style) {
        int changed = part.style ^ style;
        part.style = style;
        if (part.input != null) {
            part.input.setEnabled((style & DISABLED) == 0);
            part.node.setAlpha((style & DISABLED) == 0 ? 1 : 0.5f);
        }
        if (part.back != null) part.back.setVisibility((style & HAS_ACTION) != 0 ? View.VISIBLE : View.GONE);
        if (part.kind == BUTTON) paintButton(part);
        if (part.kind == TEXT) {
            part.label.setTextColor((style & DANGER) != 0 ? danger : (style & MUTED) != 0 ? quiet : ink);
            part.label.setTextSize(TypedValue.COMPLEX_UNIT_SP, (style & MUTED) != 0 ? 15 : 16);
            part.label.setTypeface((style & PRIMARY) != 0 ? Typeface.DEFAULT_BOLD : Typeface.DEFAULT);
        }
        if (part.kind == INPUT) {
            EditText box = (EditText) part.input;
            // Setting the type again would restart the keyboard while the user writes.
            if ((changed & (MULTILINE | PASSWORD | EMAIL | NUMBER)) != 0) {
                int end = Math.max(0, box.getSelectionEnd());
                boolean isMultiline = (style & MULTILINE) != 0;
                box.setInputType(inputType(style));
                box.setSingleLine(!isMultiline);
                if ((style & PASSWORD) != 0 && !isMultiline) box.setTransformationMethod(android.text.method.PasswordTransformationMethod.getInstance());
                box.setTypeface(Typeface.DEFAULT);
                box.setMinLines(isMultiline ? 3 : 1);
                box.setMaxLines(isMultiline ? 12 : 1);
                box.setGravity(isMultiline ? Gravity.TOP | Gravity.START : Gravity.CENTER_VERTICAL | Gravity.START);
                box.setSelection(Math.min(end, box.length()));
            }
            if ((changed & HAS_ACTION) != 0) box.setImeOptions((style & HAS_ACTION) != 0 ? EditorInfo.IME_ACTION_DONE : EditorInfo.IME_ACTION_UNSPECIFIED);
        }
        if ((changed & GROW) != 0 && part.node.getParent() != null) part.node.requestLayout();
    }

    private void open(String address) {
        try {
            startActivity(new Intent(Intent.ACTION_VIEW, Uri.parse(address)).addCategory(Intent.CATEGORY_BROWSABLE));
        } catch (android.content.ActivityNotFoundException error) {
            Log.w(TAG, "No application opens the address " + withoutData(address));
        }
    }

    // ---- Images and requests, away from the thread of the screen ----

    private void loadImage(Part part, String address) {
        try {
            byte[] bytes;
            if (address.regionMatches(true, 0, "data:", 0, 5)) {
                bytes = Base64.decode(address.substring(address.indexOf(',') + 1), Base64.DEFAULT);
            } else if (address.regionMatches(true, 0, "http", 0, 4) && address.contains("://")) {
                HttpURLConnection connection = (HttpURLConnection) new URL(address).openConnection();
                connection.setConnectTimeout(30000);
                connection.setReadTimeout(30000);
                try (InputStream input = connection.getInputStream()) {
                    bytes = read(input);
                } finally {
                    connection.disconnect();
                }
            } else {
                try (InputStream input = getAssets().open(Uri.decode(address))) {
                    bytes = read(input);
                }
            }
            BitmapFactory.Options options = new BitmapFactory.Options();
            options.inJustDecodeBounds = true;
            BitmapFactory.decodeByteArray(bytes, 0, bytes.length, options);
            // A photo of a camera needs more memory than an application has, and the screen cannot show all of it.
            for (options.inSampleSize = 1; Math.max(options.outWidth, options.outHeight) / options.inSampleSize > 2048; options.inSampleSize *= 2) { }
            options.inJustDecodeBounds = false;
            // One pixel of the image is one unit of the page in a browser, which is one dp here.
            options.inDensity = 160;
            options.inTargetDensity = 160;
            Bitmap bitmap = BitmapFactory.decodeByteArray(bytes, 0, bytes.length, options);
            if (bitmap == null) {
                Log.w(TAG, "The image '" + withoutData(address) + "' was not shown: its format is not supported.");
                return;
            }
            int width = Math.round(bitmap.getWidth() * (float) options.inSampleSize * density);
            MAIN.post(() -> {
                if (!part.address.equals(address)) return;
                part.image.setImageBitmap(bitmap);
                part.image.getLayoutParams().width = width;
                part.image.requestLayout();
                part.label.setVisibility(View.GONE);
            });
        } catch (IOException | RuntimeException error) {
            // The message of the system can repeat the address, or the one that a server redirected to.
            Log.w(TAG, "The image '" + withoutData(address) + "' was not shown: " + error.getClass().getSimpleName());
        }
    }

    /** An address for the log. Its user and its query can carry a key, and the schemes other than HTTP contain an image, a person or a number. */
    private static String withoutData(String address) {
        Uri uri = Uri.parse(address);
        String scheme = uri.getScheme();
        if (scheme == null) return String.valueOf(uri.getEncodedPath());
        return scheme.regionMatches(true, 0, "http", 0, 4) ? scheme + "://" + uri.getHost() + uri.getEncodedPath() : scheme + ":";
    }

    private static byte[] read(InputStream input) throws IOException {
        ByteArrayOutputStream output = new ByteArrayOutputStream();
        byte[] buffer = new byte[16384];
        for (int count; (count = input.read(buffer)) != -1; ) {
            output.write(buffer, 0, count);
            if (output.size() > MAX_RESPONSE) throw new IOException("The answer is too long.");
        }
        return output.toByteArray();
    }

    private static Thread daemon(Runnable work, String name) {
        Thread thread = new Thread(work, name);
        thread.setDaemon(true);
        return thread;
    }

    /** Waits for the commands of the program for as long as the process lives. */
    private static void listen(Context context) {
        daemon(() -> {
            while (true) {
                byte[] command = next();
                switch (command[0]) {
                    case 1: MAIN.post(VelaActivity::work); break;
                    case 2: BACKGROUND.execute(() -> request(command)); break;
                    default: Log.w(TAG, new String(command, 1, command.length - 1, UTF_8)); break;
                }
            }
        }, "vela-commands").start();
        if (context.checkSelfPermission(android.Manifest.permission.ACCESS_NETWORK_STATE) != android.content.pm.PackageManager.PERMISSION_GRANTED) return;
        ConnectivityManager network = (ConnectivityManager) context.getSystemService(CONNECTIVITY_SERVICE);
        setOnline(network.getActiveNetwork() == null ? 0 : 1);
        network.registerDefaultNetworkCallback(new ConnectivityManager.NetworkCallback() {
            @Override public void onAvailable(Network available) { setOnline(1); }
            @Override public void onLost(Network lost) { setOnline(0); }
        });
    }

    private static void work() {
        try {
            byte[] screen = runWork();
            // Without an activity there is nothing to draw. The next one starts with the whole screen.
            if (current != null) current.show(screen);
        } catch (RuntimeException error) {
            Log.e(TAG, String.valueOf(error.getMessage()));
        }
    }

    private static void request(byte[] command) {
        ByteBuffer data = ByteBuffer.wrap(command, 1, command.length - 1).order(ByteOrder.LITTLE_ENDIAN);
        int id = data.getInt();
        int limit = data.getInt();
        HttpURLConnection[] open = new HttpURLConnection[1];
        AtomicBoolean isLate = new AtomicBoolean();
        ScheduledFuture<?> timer = null;
        try {
            String method = text(data, command), address = text(data, command), body = text(data, command);
            if (!address.regionMatches(true, 0, "https://", 0, 8) && !address.regionMatches(true, 0, "http://", 0, 7)) {
                respond(id, 0, ("The address '" + address + "' must start with https:// or http://, because this application has no server of its own.").getBytes(UTF_8));
                return;
            }
            HttpURLConnection connection = (HttpURLConnection) new URL(address).openConnection();
            open[0] = connection;
            connection.setConnectTimeout(limit);
            connection.setReadTimeout(limit);
            connection.setRequestMethod(method);
            if (!body.isEmpty()) connection.setRequestProperty("Content-Type", "text/plain; charset=utf-8");
            for (int count = data.getInt(); count > 0; count--) connection.setRequestProperty(text(data, command), text(data, command));
            // The limits of the connection start again with each part of the answer, so this one ends the whole request.
            timer = TIMER.schedule(() -> {
                isLate.set(true);
                connection.disconnect();
            }, limit, TimeUnit.MILLISECONDS);
            if (!body.isEmpty()) {
                byte[] bytes = body.getBytes(UTF_8);
                connection.setDoOutput(true);
                connection.setFixedLengthStreamingMode(bytes.length);
                try (OutputStream output = connection.getOutputStream()) {
                    output.write(bytes);
                }
            }
            int status = connection.getResponseCode();
            InputStream input = status >= 400 ? connection.getErrorStream() : connection.getInputStream();
            byte[] answer = input == null ? NOTHING : read(input);
            respond(id, status, answer);
        } catch (IOException | RuntimeException error) {
            String reason = isLate.get() || error instanceof java.net.SocketTimeoutException ? "The server did not answer in " + limit + " ms."
                : "The request failed: " + error.getMessage();
            respond(id, 0, reason.getBytes(UTF_8));
        } finally {
            if (timer != null) timer.cancel(false);
            if (open[0] != null) open[0].disconnect();
        }
    }

    // ---- Shapes ----

    /** Never less than one pixel, so that a line is visible on any screen. */
    private int px(float dp) { return dp > 0 ? Math.max(1, Math.round(dp * density)) : Math.round(dp * density); }

    private TextView label(float size, int color) {
        TextView label = new TextView(this);
        label.setTextSize(TypedValue.COMPLEX_UNIT_SP, size);
        label.setTextColor(color);
        return label;
    }

    private LinearLayout column(float gap) {
        LinearLayout column = new LinearLayout(this);
        column.setOrientation(LinearLayout.VERTICAL);
        GradientDrawable space = new GradientDrawable();
        space.setSize(1, px(gap));
        column.setDividerDrawable(space);
        column.setShowDividers(LinearLayout.SHOW_DIVIDER_MIDDLE);
        return column;
    }

    private GradientDrawable shape(int fill, int border, float radius) { return shape(fill, border, radius, 1); }

    private GradientDrawable shape(int fill, int border, float radius, float width) {
        GradientDrawable shape = new GradientDrawable();
        shape.setColor(fill);
        shape.setCornerRadius(px(radius));
        if (border != 0) shape.setStroke(px(width), border);
        return shape;
    }

    /** Points to the start of the line, or down. */
    private static final class Arrow extends Drawable {
        private final Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final float density;
        private final boolean isDown;

        Arrow(int color, float density, boolean isDown) {
            this.density = density;
            this.isDown = isDown;
            paint.setColor(color);
            paint.setStyle(Paint.Style.STROKE);
            paint.setStrokeWidth(2 * density);
            paint.setStrokeCap(Paint.Cap.ROUND);
            paint.setStrokeJoin(Paint.Join.ROUND);
        }

        @Override public void draw(Canvas canvas) {
            float x = getBounds().exactCenterX(), y = getBounds().exactCenterY(), side = (isDown ? 5 : 8) * density;
            Path path = new Path();
            if (isDown) {
                path.moveTo(x - side, y - side / 2);
                path.lineTo(x, y + side / 2);
                path.lineTo(x + side, y - side / 2);
            } else {
                float half = getLayoutDirection() == View.LAYOUT_DIRECTION_RTL ? -side / 2 : side / 2;
                path.moveTo(x + half, y - side);
                path.lineTo(x - half, y);
                path.lineTo(x + half, y + side);
            }
            canvas.drawPath(path, paint);
        }

        @Override public int getIntrinsicWidth() { return Math.round(20 * density); }
        @Override public int getIntrinsicHeight() { return Math.round(20 * density); }
        @Override public void setAlpha(int alpha) { paint.setAlpha(alpha); }
        @Override public void setColorFilter(android.graphics.ColorFilter filter) { paint.setColorFilter(filter); }
        @SuppressWarnings("deprecation")
        @Override public int getOpacity() { return PixelFormat.TRANSLUCENT; }
    }

    /** Keeps the lines short on a wide screen. */
    private static final class Page extends FrameLayout {
        private final int limit;

        Page(Context context, int limit) {
            super(context);
            this.limit = limit;
        }

        @Override protected void onMeasure(int width, int height) {
            int side = Math.max(0, (MeasureSpec.getSize(width) - limit) / 2);
            if (side != getPaddingLeft()) setPadding(side, 0, side, 0);
            super.onMeasure(width, height);
        }
    }

    /** Places views from side to side and starts another line when they do not fit, as DesktopRow.cs and app.css do. */
    private static final class Row extends ViewGroup {
        private final int gap, growing;
        private final ArrayList<int[]> lines = new ArrayList<>();

        Row(Context context, int gap, int growing) {
            super(context);
            this.gap = gap;
            this.growing = growing;
        }

        private static boolean grows(View child) { return (((Part) child.getTag()).style & GROW) != 0; }

        @Override protected void onMeasure(int widthSpec, int heightSpec) {
            boolean hasLimit = MeasureSpec.getMode(widthSpec) != MeasureSpec.UNSPECIFIED;
            int limit = hasLimit ? MeasureSpec.getSize(widthSpec) : Integer.MAX_VALUE / 2;
            int any = MeasureSpec.makeMeasureSpec(0, MeasureSpec.UNSPECIFIED);
            lines.clear();
            int widest = 0, total = 0;
            for (int start = 0; start < getChildCount(); ) {
                int end = start, used = 0, shares = 0, height = 0;
                for (; end < getChildCount(); end++) {
                    View child = getChildAt(end);
                    if (child.getVisibility() == GONE) continue;
                    boolean grows = grows(child);
                    if (!grows) child.measure(hasLimit ? MeasureSpec.makeMeasureSpec(limit, MeasureSpec.AT_MOST) : any, any);
                    int next = used + (used > 0 ? gap : 0) + (grows ? Math.min(growing, limit) : child.getMeasuredWidth());
                    if (used > 0 && next > limit) break;
                    used = next;
                    if (grows) shares++;
                }
                int free = shares > 0 && hasLimit ? Math.max(0, limit - used) : 0;
                for (int index = start; index < end; index++) {
                    View child = getChildAt(index);
                    if (child.getVisibility() == GONE) continue;
                    if (grows(child)) child.measure(MeasureSpec.makeMeasureSpec(Math.min(growing, limit) + free / shares, MeasureSpec.EXACTLY), any);
                    height = Math.max(height, child.getMeasuredHeight());
                }
                lines.add(new int[] { start, end, height });
                widest = Math.max(widest, used + free);
                total += height + (total > 0 ? gap : 0);
                start = end;
            }
            setMeasuredDimension(MeasureSpec.getMode(widthSpec) == MeasureSpec.EXACTLY ? limit : widest, total);
        }

        @Override protected void onLayout(boolean changed, int left, int top, int right, int bottom) {
            boolean isReversed = getLayoutDirection() == LAYOUT_DIRECTION_RTL;
            int y = 0;
            for (int[] line : lines) {
                int x = 0;
                for (int index = line[0]; index < line[1]; index++) {
                    View child = getChildAt(index);
                    if (child.getVisibility() == GONE) continue;
                    int kind = ((Part) child.getTag()).kind;
                    int free = line[2] - child.getMeasuredHeight();
                    // The boxes of labeled controls are level with each other and with the buttons beside them.
                    int offset = kind == INPUT || kind == SELECT ? free : free / 2;
                    int start = isReversed ? right - left - x - child.getMeasuredWidth() : x;
                    child.layout(start, y + offset, start + child.getMeasuredWidth(), y + offset + child.getMeasuredHeight());
                    x += child.getMeasuredWidth() + gap;
                }
                y += line[2] + gap;
            }
        }
    }
}
