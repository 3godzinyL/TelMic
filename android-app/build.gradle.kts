// Wersje zweryfikowane w PLAN.md (grudzień 2026). Zaktualizuj w razie nowszych.
plugins {
    id("com.android.application") version "9.4.1" apply false
    // AGP 9.4: Kotlin jest wbudowany w plugin Androida; doklejamy tylko kompilator Compose.
    id("org.jetbrains.kotlin.plugin.compose") version "2.2.0" apply false
}
