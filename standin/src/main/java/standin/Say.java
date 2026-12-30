package standin;

import android.app.Application;
import android.content.AttributionSource;
import android.content.Context;
import android.content.ContextWrapper;
import android.media.AudioAttributes;
import android.media.AudioFormat;
import android.media.AudioManager;
import android.media.AudioTrack;
import android.os.Looper;
import android.os.Process;
import java.io.File;
import java.lang.reflect.Field;
import java.lang.reflect.InvocationTargetException;
import java.lang.reflect.Method;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.file.Files;

/**
 * Is the microphone of one app, because the emulator's own doesn't work without a sound card. Started
 * with app_process. Whatever lands in /data/local/tmp/say.wav is heard by that app once.
 */
public class Say {
    private static final File FILE = new File("/data/local/tmp/say.wav");
    /** Ends the sound early. */
    private static final File STOP = new File("/data/local/tmp/say.stop");

    public static void main(String[] args) {
        try {
            run(Integer.parseInt(args[0]));
        } catch (Throwable t) {
            while (t instanceof InvocationTargetException) t = t.getCause();
            t.printStackTrace(System.out);
        }
        System.exit(1);
    }

    private static class Shell extends ContextWrapper {
        Shell(Context base) { super(base); }
        @Override public String getPackageName() { return "com.android.shell"; }
        @Override public String getOpPackageName() { return "com.android.shell"; }
        @Override public Context getApplicationContext() { return this; }
        @Override public AttributionSource getAttributionSource() {
            return new AttributionSource.Builder(Process.myUid()).setPackageName("com.android.shell").build();
        }
    }

    private static void run(int uid) throws Exception {
        Class<?> vm = Class.forName("dalvik.system.VMRuntime");
        Method exempt = vm.getDeclaredMethod("setHiddenApiExemptions", String[].class);
        exempt.invoke(vm.getDeclaredMethod("getRuntime").invoke(null), (Object) new String[] {"L"});
        Looper.prepareMainLooper();
        Class<?> threads = Class.forName("android.app.ActivityThread");
        Object thread = threads.getMethod("systemMain").invoke(null);
        Context context = new Shell((Context) threads.getMethod("getSystemContext").invoke(thread));
        Application app = new Application();
        Method attach = ContextWrapper.class.getDeclaredMethod("attachBaseContext", Context.class);
        attach.setAccessible(true);
        attach.invoke(app, context);
        Field first = threads.getDeclaredField("mInitialApplication");
        first.setAccessible(true);
        first.set(thread, app);

        String p = "android.media.audiopolicy.";
        Class<?> rule = Class.forName(p + "AudioMixingRule"), ruleBuilder = Class.forName(p + "AudioMixingRule$Builder");
        Class<?> mixClass = Class.forName(p + "AudioMix"), mixBuilder = Class.forName(p + "AudioMix$Builder");
        Class<?> policy = Class.forName(p + "AudioPolicy"), policyBuilder = Class.forName(p + "AudioPolicy$Builder");
        AudioFormat format = new AudioFormat.Builder().setSampleRate(48000).setChannelMask(AudioFormat.CHANNEL_OUT_STEREO)
                .setEncoding(AudioFormat.ENCODING_PCM_16BIT).build();
        Object rules = ruleBuilder.getConstructor().newInstance();
        ruleBuilder.getMethod("setTargetMixRole", int.class).invoke(rules, rule.getField("MIX_ROLE_INJECTOR").getInt(null));
        ruleBuilder.getMethod("addMixRule", int.class, Object.class).invoke(rules, rule.getField("RULE_MATCH_UID").getInt(null), uid);
        Object mixes = mixBuilder.getConstructor(rule).newInstance(ruleBuilder.getMethod("build").invoke(rules));
        mixBuilder.getMethod("setFormat", AudioFormat.class).invoke(mixes, format);
        mixBuilder.getMethod("setRouteFlags", int.class).invoke(mixes, mixClass.getField("ROUTE_FLAG_LOOP_BACK").getInt(null));
        Object mix = mixBuilder.getMethod("build").invoke(mixes);
        Object policies = policyBuilder.getConstructor(Context.class).newInstance(context);
        policyBuilder.getMethod("addMix", mixClass).invoke(policies, mix);
        Object made = policyBuilder.getMethod("build").invoke(policies);
        AudioManager audio = AudioManager.class.getConstructor(Context.class).newInstance(context);
        Object code = AudioManager.class.getMethod("registerAudioPolicy", policy).invoke(audio, made);
        if ((Integer) code != 0) throw new IllegalStateException("route refused " + code);

        String address = (String) mixClass.getMethod("getRegistration").invoke(mix);
        AudioAttributes.Builder attributes = new AudioAttributes.Builder();
        attributes.setUsage(AudioAttributes.class.getField("USAGE_VIRTUAL_SOURCE").getInt(null));
        AudioAttributes.Builder.class.getMethod("addTag", String.class).invoke(attributes, address.startsWith("addr=") ? address : "addr=" + address);
        AudioTrack track = new AudioTrack.Builder().setAudioAttributes(attributes.build()).setAudioFormat(format)
                .setBufferSizeInBytes(48000 * 4 / 5).setContext(context).build();
        track.play();
        System.out.println("ready");

        short[] quiet = new short[960 * 2];
        while (true) {
            if (!FILE.exists()) {
                track.write(quiet, 0, quiet.length);
                continue;
            }
            byte[] bytes = Files.readAllBytes(FILE.toPath());
            FILE.delete();
            ByteBuffer sound = ByteBuffer.wrap(bytes, 44, bytes.length - 44).order(ByteOrder.LITTLE_ENDIAN);
            short[] piece = new short[960 * 2];
            float last = 0;
            STOP.delete();
            while (sound.remaining() >= 640 && !STOP.exists()) {
                for (int i = 0; i < 320; i++) {
                    float now = sound.getShort();
                    for (int k = 0; k < 3; k++) {
                        short v = (short) (last + (now - last) * (k + 1) / 3);
                        piece[(i * 3 + k) * 2] = v;
                        piece[(i * 3 + k) * 2 + 1] = v;
                    }
                    last = now;
                }
                track.write(piece, 0, piece.length);
            }
            System.out.println("said");
        }
    }
}
