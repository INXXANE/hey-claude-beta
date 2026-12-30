// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
import org.jetbrains.kotlin.gradle.dsl.JvmTarget

plugins {
    alias(libs.plugins.android.application)
    alias(libs.plugins.kotlin.android)
    alias(libs.plugins.kotlin.compose)
}

// The key that signs the published app. It isn't in the repository; without it the app gets the debug key.
val key = rootProject.file("signing/personal.p12")

// Where "Send" on the Logs page puts a log (relay/worker.js). Without an address there is no "Send".
val logs = providers.gradleProperty("logsUrl").orNull ?: System.getenv("LOGS_URL").orEmpty()

// The number of the build on GitHub, which is also in the name of the release.
val build = (providers.gradleProperty("build").orNull ?: System.getenv("BUILD_NUMBER"))?.toIntOrNull() ?: 0

// Where "Check for updates" looks. The build's own test uses another place.
val updates = providers.gradleProperty("updatesUrl")
    .getOrElse("https://api.github.com/repos/INXXANE/hey-claude-beta/releases?per_page=50")

android {
    namespace = "io.github.serifdrms.heyclaude"
    compileSdk = 37

    defaultConfig {
        applicationId = "io.github.serifdrms.heyclaude.personal"
        minSdk = 30 // wireless debugging
        targetSdk = 36
        versionCode = build + 100
        versionName = "1.0.$build"
        buildConfigField("int", "BUILD", "$build")
        buildConfigField("String", "UPDATES_URL", "\"$updates\"")
        buildConfigField("String", "LOGS_URL", "\"$logs\"")

        // Real phones only; keeps the APK small.
        ndk {
            abiFilters += providers.gradleProperty("abi").getOrElse("arm64-v8a,armeabi-v7a").split(',')
        }
    }

    // The same key signs every build, so a new version installs over the old one.
    signingConfigs {
        create("personal") {
            storeFile = key
            storeType = "pkcs12"
            storePassword = "heyclaude"
            keyAlias = "personal"
            keyPassword = "heyclaude"
        }
    }

    lint {
        checkReleaseBuilds = false
    }

    buildTypes {
        release {
            signingConfig = signingConfigs.getByName(if (key.exists()) "personal" else "debug")
            isMinifyEnabled = true
            isShrinkResources = true
            proguardFiles(
                getDefaultProguardFile("proguard-android-optimize.txt"),
                "proguard-rules.pro"
            )
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    buildFeatures {
        compose = true
        buildConfig = true
    }
}

kotlin {
    compilerOptions {
        jvmTarget.set(JvmTarget.JVM_17)
    }
}

dependencies {
    implementation(libs.androidx.core.ktx)
    implementation(libs.androidx.activity.compose)
    implementation(libs.androidx.lifecycle.runtime.compose)
    implementation(platform(libs.androidx.compose.bom))
    implementation(libs.androidx.compose.ui)
    implementation(libs.androidx.compose.ui.tooling.preview)
    implementation(libs.androidx.compose.material3)
    implementation(libs.onnxruntime.android)
    implementation(libs.libadb.android)
    implementation(libs.conscrypt.android)
    implementation(libs.bouncycastle.pkix)

    debugImplementation(libs.androidx.compose.ui.tooling)

    testImplementation(libs.junit)
    testImplementation(libs.json)
}

// So that the log of a build says why a test failed.
tasks.withType<Test>().configureEach {
    testLogging { exceptionFormat = org.gradle.api.tasks.testing.logging.TestExceptionFormat.FULL }
}
