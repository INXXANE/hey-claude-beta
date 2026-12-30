package standin;

import android.app.Activity;
import android.content.SharedPreferences;
import android.media.AudioAttributes;
import android.media.AudioFormat;
import android.media.AudioRecord;
import android.media.AudioTrack;
import android.media.MediaRecorder;
import android.os.Bundle;
import android.util.Log;
import android.widget.TextView;
import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Paths;

/** Does with the microphone what Claude's voice mode does, and logs how loud each tenth of a second was. */
public class Listen extends Activity {
    private volatile boolean on = true;

    @Override
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        TextView text = new TextView(this);
        text.setText("Stand-in for Claude is listening");
        text.setPadding(80, 300, 80, 80);
        setContentView(text);
        Log.i("StandIn", "opened by " + getIntent().getAction());
        new Thread(this::listen).start();
    }

    /** Once for every new content of /data/local/tmp/claude.ends, Claude ends the call by itself, as the real one sometimes does. */
    private boolean endsByItself() {
        try {
            String now = new String(Files.readAllBytes(Paths.get("/data/local/tmp/claude.ends")));
            SharedPreferences done = getSharedPreferences("ends", MODE_PRIVATE);
            if (now.equals(done.getString("last", ""))) return false;
            done.edit().putString("last", now).commit();
            return true;
        } catch (IOException e) {
            return false;
        }
    }

    private void listen() {
        int pieces = endsByItself() ? 10 : 120;
        AudioRecord mic = new AudioRecord(MediaRecorder.AudioSource.VOICE_RECOGNITION, 16000,
                AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT, 32000);
        // Like Claude, it keeps its sound open for the whole call, also when nobody speaks.
        AudioTrack sound = new AudioTrack.Builder()
                .setAudioAttributes(new AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_MEDIA).build())
                .setAudioFormat(new AudioFormat.Builder().setSampleRate(16000)
                    .setChannelMask(AudioFormat.CHANNEL_OUT_MONO).setEncoding(AudioFormat.ENCODING_PCM_16BIT).build())
                .setBufferSizeInBytes(16000).build();
        sound.play();
        mic.startRecording();
        boolean gap = Files.exists(Paths.get("/data/local/tmp/claude.gap"));
        short[] piece = new short[1600];
        StringBuilder levels = new StringBuilder();
        for (int i = 0; on && i < pieces; i++) {
            if (gap && i == 60) {
                Log.i("StandIn", "microphone off between turns");
                mic.stop();
                pause(2500);
                mic.startRecording();
                Log.i("StandIn", "microphone on again");
            }
            sound.write(new short[1600], 0, 1600, AudioTrack.WRITE_NON_BLOCKING);
            int n = 0;
            while (n < piece.length) {
                int got = mic.read(piece, n, piece.length - n);
                if (got <= 0) break;
                n += got;
            }
            double sum = 0;
            for (short s : piece) sum += (double) s * s;
            levels.append((int) Math.sqrt(sum / piece.length)).append(' ');
            if (i % 10 == 9) {
                Log.i("StandIn", "levels " + levels);
                levels.setLength(0);
            }
        }
        mic.stop();
        mic.release();
        Log.i("StandIn", pieces == 10 ? "ends by itself" : "done");
        pause(1000);
        sound.release();
        runOnUiThread(this::finish);
    }

    private static void pause(long ms) {
        try {
            Thread.sleep(ms);
        } catch (InterruptedException e) {
            Thread.currentThread().interrupt();
        }
    }

    @Override
    protected void onDestroy() {
        on = false;
        super.onDestroy();
    }
}
