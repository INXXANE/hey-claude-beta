package standin;

import android.app.Activity;
import android.content.Intent;
import android.os.Bundle;
import android.view.Gravity;
import android.widget.FrameLayout;
import android.widget.ImageButton;
import android.widget.TextView;

/** An open chat with a button for voice mode, like Claude's. */
public class Chat extends Activity {
    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        FrameLayout all = new FrameLayout(this);
        TextView text = new TextView(this);
        text.setText("Voice mode");
        text.setPadding(80, 300, 80, 80);
        all.addView(text);
        ImageButton button = new ImageButton(this);
        button.setImageResource(android.R.drawable.ic_btn_speak_now);
        button.setContentDescription("Use voice mode");
        button.setOnClickListener(v -> startActivity(new Intent(this, Listen.class).setAction("the button in the chat")));
        FrameLayout.LayoutParams place = new FrameLayout.LayoutParams(200, 200, Gravity.BOTTOM | Gravity.END);
        place.setMargins(0, 0, 60, 260);
        all.addView(button, place);
        setContentView(all);
    }
}
