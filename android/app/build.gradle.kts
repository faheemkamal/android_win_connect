plugins {
    alias(libs.plugins.android.application)
    alias(libs.plugins.kotlin.compose)
    alias(libs.plugins.kotlin.serialization)
}

android {
    namespace = "dev.phonebridge.android"
    // Compile against the newest SDK (required by current AndroidX); runtime behaviour is set by targetSdk.
    compileSdk {
        version = release(37) { minorApiLevel = 2 }
    }

    defaultConfig {
        applicationId = "dev.phonebridge.android"
        minSdk = 29
        targetSdk = 36
        // CI passes -PversionCode/-PversionName (see .github/workflows/build.yml); local builds use these defaults.
        versionCode = providers.gradleProperty("versionCode").orNull?.toIntOrNull() ?: 1
        versionName = providers.gradleProperty("versionName").orNull ?: "0.1.0"
    }

    // Optional stable release signing. Provide these (e.g. from CI secrets) to sign release builds
    // with your own key; otherwise release builds fall back to the debug key.
    fun env(name: String): String? = System.getenv(name)?.takeIf { it.isNotBlank() }
    val keystorePath = env("PHONEBRIDGE_KEYSTORE")
    signingConfigs {
        if (keystorePath != null) {
            create("release") {
                storeFile = file(keystorePath)
                storePassword = env("PHONEBRIDGE_KEYSTORE_PASSWORD")
                keyAlias = env("PHONEBRIDGE_KEY_ALIAS") ?: "phonebridge"
                keyPassword = env("PHONEBRIDGE_KEY_PASSWORD") ?: env("PHONEBRIDGE_KEYSTORE_PASSWORD")
            }
        }
    }

    buildTypes {
        release {
            isMinifyEnabled = false
            signingConfig = signingConfigs.findByName("release") ?: signingConfigs.getByName("debug")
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

    lint {
        // targetSdk stays at 36 on purpose: Android 17 (API 37) adds a local-network permission
        // that needs a runtime prompt; adopt it deliberately rather than by accident.
        disable += setOf("OldTargetApi", "UseKtx", "DataExtractionRules", "ObsoleteSdkInt")
        abortOnError = true
    }

    packaging {
        resources {
            excludes += setOf("META-INF/AL2.0", "META-INF/LGPL2.1", "META-INF/versions/9/previous-compilation-data.bin")
        }
    }
}

dependencies {
    implementation(project(":protocol"))
    implementation(libs.kotlinx.coroutines.android)
    implementation(libs.androidx.core.ktx)
    implementation(libs.androidx.activity.compose)
    implementation(libs.androidx.lifecycle.runtime.compose)
    implementation(platform(libs.compose.bom))
    implementation(libs.compose.ui)
    implementation(libs.compose.ui.tooling.preview)
    implementation(libs.compose.material3)
    implementation(libs.compose.material.icons.core)
    testImplementation(libs.junit)
}
