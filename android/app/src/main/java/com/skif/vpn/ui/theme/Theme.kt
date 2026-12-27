package com.skif.vpn.ui.theme

import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.graphics.Color

data class SkifPalette(
    val bg: Color,
    val surface: Color,
    val surfaceSubtle: Color,
    val border: Color,
    val ink: Color,
    val inkSecondary: Color,
    val accent: Color,
    val accentSoft: Color,
    val onAccent: Color,
    val ok: Color,
    val okSoft: Color,
    val warn: Color,
    val err: Color,
    val errSoft: Color
)

val LightSkifPalette = SkifPalette(
    bg = Color(0xFFF6F7F9),
    surface = Color(0xFFFFFFFF),
    surfaceSubtle = Color(0xFFEEF1F5),
    border = Color(0xFFDCE2EA),
    ink = Color(0xFF16202A),
    inkSecondary = Color(0xFF4A5A6A),
    accent = Color(0xFF2B5B84),
    accentSoft = Color(0xFFE8F0F7),
    onAccent = Color(0xFFFFFFFF),
    ok = Color(0xFF1B7A54),
    okSoft = Color(0xFFE6F4EE),
    warn = Color(0xFF9E5E14),
    err = Color(0xFFB43636),
    errSoft = Color(0xFFFBECEC)
)

val DarkSkifPalette = SkifPalette(
    bg = Color(0xFF11161C),
    surface = Color(0xFF181F27),
    surfaceSubtle = Color(0xFF202934),
    border = Color(0xFF2B3745),
    ink = Color(0xFFEDF2F7),
    inkSecondary = Color(0xFFA4B5C7),
    accent = Color(0xFF6AA4D6),
    accentSoft = Color(0xFF1D2D3D),
    onAccent = Color(0xFF0D151D),
    ok = Color(0xFF4AC390),
    okSoft = Color(0xFF152E25),
    warn = Color(0xFFE3A456),
    err = Color(0xFFEB7B7B),
    errSoft = Color(0xFF331B1E)
)

val LocalSkifPalette = staticCompositionLocalOf { LightSkifPalette }

@Composable
fun SkifTheme(darkTheme: Boolean, content: @Composable () -> Unit) {
    val palette = if (darkTheme) DarkSkifPalette else LightSkifPalette
    val colorScheme = if (darkTheme) {
        darkColorScheme(
            primary = palette.accent,
            onPrimary = palette.onAccent,
            background = palette.bg,
            onBackground = palette.ink,
            surface = palette.surface,
            onSurface = palette.ink,
            surfaceVariant = palette.surfaceSubtle,
            onSurfaceVariant = palette.inkSecondary,
            outline = palette.border,
            error = palette.err
        )
    } else {
        lightColorScheme(
            primary = palette.accent,
            onPrimary = palette.onAccent,
            background = palette.bg,
            onBackground = palette.ink,
            surface = palette.surface,
            onSurface = palette.ink,
            surfaceVariant = palette.surfaceSubtle,
            onSurfaceVariant = palette.inkSecondary,
            outline = palette.border,
            error = palette.err
        )
    }

    CompositionLocalProvider(LocalSkifPalette provides palette) {
        MaterialTheme(
            colorScheme = colorScheme,
            content = content
        )
    }
}
