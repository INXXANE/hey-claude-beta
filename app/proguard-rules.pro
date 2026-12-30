# ONNX Runtime calls into these classes from native code.
-keep class ai.onnxruntime.** { *; }

# The ADB client and the crypto it uses look up their own classes by name.
-keep class io.github.muntashirakon.adb.** { *; }
-keep class org.bouncycastle.jcajce.provider.** { *; }
-keep class org.bouncycastle.jce.provider.** { *; }
-keep class org.conscrypt.** { *; }
-dontwarn org.conscrypt.**
-dontwarn org.bouncycastle.**
-dontwarn javax.annotation.**

# Started by name over wireless debugging.
-keep class io.github.serifdrms.heyclaude.adb.AdbHelper { public static void main(java.lang.String[]); }

# Keeps errors in the log readable.
-keepattributes SourceFile,LineNumberTable
-dontobfuscate
