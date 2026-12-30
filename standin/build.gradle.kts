plugins {
    alias(libs.plugins.android.application)
}

android {
    namespace = "standin"
    compileSdk = 37
    defaultConfig {
        applicationId = "com.anthropic.claude"
        minSdk = 34
        targetSdk = 36
        versionCode = 1
        versionName = "stand-in"
    }
}
