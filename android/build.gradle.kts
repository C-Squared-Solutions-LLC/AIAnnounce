plugins {
    id("com.android.application") version "9.5.3" apply false
    // AGP 9 compiles Kotlin itself (built-in Kotlin); this plugin's version also sets the Kotlin version it uses.
    id("org.jetbrains.kotlin.plugin.compose") version "2.5.0" apply false
}
