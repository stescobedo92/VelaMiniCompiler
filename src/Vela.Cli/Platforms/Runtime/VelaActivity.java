package org.vela.runtime;

import android.app.Activity;
import android.os.Bundle;
import android.view.View;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;
import java.io.ByteArrayOutputStream;
import java.io.InputStream;
import org.json.JSONArray;
import org.json.JSONObject;

public final class VelaActivity extends Activity {
    static { System.loadLibrary("vela"); }
    private static native int initial();
    private static native int update(int state, int action);
    private static native int view(int state, int field);

    private int state;
    private String[] labels;
    private TextView[] values;

    @Override protected void onCreate(Bundle saved) {
        super.onCreate(saved);
        ScrollView scroll = new ScrollView(this);
        scroll.setFitsSystemWindows(true);
        LinearLayout panel = new LinearLayout(this);
        panel.setOrientation(LinearLayout.VERTICAL);
        int padding = Math.round(24 * getResources().getDisplayMetrics().density);
        panel.setPadding(padding, padding, padding, padding);
        scroll.addView(panel);
        setContentView(scroll);
        try (InputStream input = getAssets().open("app.json")) {
            ByteArrayOutputStream data = new ByteArrayOutputStream();
            byte[] buffer = new byte[1024];
            int count;
            while ((count = input.read(buffer)) != -1) data.write(buffer, 0, count);
            JSONObject app = new JSONObject(data.toString("UTF-8"));
            setTitle(app.getString("title"));
            TextView title = new TextView(this);
            title.setText(getTitle());
            title.setTextSize(28);
            title.setPadding(0, 0, 0, padding);
            panel.addView(title);

            JSONArray fields = app.getJSONArray("fields");
            values = new TextView[fields.length()];
            labels = new String[fields.length()];
            for (int i = 0; i < fields.length(); ++i) {
                labels[i] = fields.getString(i);
                values[i] = new TextView(this);
                values[i].setTextSize(i == 0 ? 24 : 18);
                values[i].setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
                values[i].setPadding(0, 0, 0, padding / 2);
                panel.addView(values[i]);
            }
            render(saved == null ? initial() : saved.getInt("state"));
            JSONArray actions = app.getJSONArray("actions");
            for (int i = 0; i < actions.length(); ++i) {
                final int index = i;
                Button button = new Button(this);
                button.setAllCaps(false);
                button.setText(actions.getString(i));
                button.setOnClickListener(v -> render(update(state, index)));
                panel.addView(button);
            }
        } catch (java.io.IOException | org.json.JSONException error) {
            throw new IllegalStateException("Invalid app manifest", error);
        }
    }

    private void render(int next) {
        state = next;
        for (int i = 0; i < values.length; ++i)
            values[i].setText(labels[i] + "  " + view(state, i));
    }

    @Override protected void onSaveInstanceState(Bundle saved) {
        super.onSaveInstanceState(saved);
        saved.putInt("state", state);
    }
}
