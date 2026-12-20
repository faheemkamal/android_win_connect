// Pure Kotlin/JVM module: everything about the wire protocol (framing, messages, TLS, pairing,
// discovery). It has no Android dependencies so it can be unit-tested on a plain JVM and
// interop-tested against the Windows (.NET) implementation.
plugins {
    alias(libs.plugins.kotlin.jvm)
    alias(libs.plugins.kotlin.serialization)
}

java {
    sourceCompatibility = JavaVersion.VERSION_17
    targetCompatibility = JavaVersion.VERSION_17
}

kotlin {
    compilerOptions {
        jvmTarget.set(org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_17)
    }
}

dependencies {
    api(libs.kotlinx.serialization.json)
    api(libs.kotlinx.coroutines.core)
    testImplementation(libs.junit)
    testImplementation(libs.kotlinx.coroutines.test)
}

tasks.test {
    // The interop test talks to the .NET server started by tools/interop-test.sh; it is skipped
    // unless PHONEBRIDGE_INTEROP_PORT is set.
    environment("PHONEBRIDGE_INTEROP_PORT", System.getenv("PHONEBRIDGE_INTEROP_PORT") ?: "")
    testLogging {
        events("passed", "skipped", "failed")
        showStandardStreams = true
        exceptionFormat = org.gradle.api.tasks.testing.logging.TestExceptionFormat.FULL
    }
}
