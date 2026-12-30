package standin;

import android.app.Activity;
import android.media.AudioAttributes;
import android.media.AudioFocusRequest;
import android.media.AudioFormat;
import android.media.AudioManager;
import android.media.AudioTrack;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.util.Log;
import java.io.IOException;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.file.Files;
import java.nio.file.Paths;

/** Plays /data/local/tmp/music.wav while it is open. */
public class Music extends Activity {
    private static final int RATE = 16000;
    private volatile boolean open = true, paused;

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        new Thread(() -> {
            AudioTrack track = new AudioTrack.Builder()
                .setAudioAttributes(new AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_MEDIA)
                    .setContentType(AudioAttributes.CONTENT_TYPE_MUSIC).build())
                .setAudioFormat(new AudioFormat.Builder().setSampleRate(RATE)
                    .setChannelMask(AudioFormat.CHANNEL_OUT_MONO).setEncoding(AudioFormat.ENCODING_PCM_16BIT).build())
                .setBufferSizeInBytes(RATE / 5).build();
            // Pauses for others, like music apps do.
            AudioManager audio = getSystemService(AudioManager.class);
            AudioFocusRequest focus = new AudioFocusRequest.Builder(AudioManager.AUDIOFOCUS_GAIN)
                .setAudioAttributes(new AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_MEDIA).build())
                .setOnAudioFocusChangeListener(change -> {
                    paused = change < 0;
                    Log.i("StandIn", paused ? "music pauses" : "music goes on");
                }, new Handler(Looper.getMainLooper())).build();
            audio.requestAudioFocus(focus);
            track.play();
            try {
                byte[] bytes = Files.readAllBytes(Paths.get("/data/local/tmp/music.wav"));
                short[] sound = new short[(bytes.length - 44) / 2];
                ByteBuffer.wrap(bytes, 44, sound.length * 2).order(ByteOrder.LITTLE_ENDIAN).asShortBuffer().get(sound);
                Log.i("StandIn", "music starts");
                for (int at = 0; open && at < sound.length; at += 320) {
                    if (paused) {
                        track.pause();
                        while (open && paused) Thread.sleep(20);
                        track.play();
                    }
                    track.write(sound, at, Math.min(320, sound.length - at));
                }
                Log.i("StandIn", "music ends");
            } catch (IOException | InterruptedException e) {
                Log.i("StandIn", "no music: " + e);
            }
            track.release();
            audio.abandonAudioFocusRequest(focus);
        }).start();
    }

    @Override protected void onStop() {
        open = false;
        super.onStop();
        finish();
    }
}
