package com.skif.vpn.ui.screens

object ServerFlags {
    private val hints: List<Pair<Regex, String>> = listOf(
        Regex("nuremberg|frankfurt|falkenstein|berlin|munich|germany|германи", RegexOption.IGNORE_CASE) to "🇩🇪",
        Regex("amsterdam|netherlands|holland|нидерланд|амстердам", RegexOption.IGNORE_CASE) to "🇳🇱",
        Regex("london|manchester|united kingdom|britain|великобритан|лондон|\\buk\\b", RegexOption.IGNORE_CASE) to "🇬🇧",
        Regex("stockholm|sweden|швеци|стокгольм", RegexOption.IGNORE_CASE) to "🇸🇪",
        Regex("helsinki|finland|финлянди|хельсинки", RegexOption.IGNORE_CASE) to "🇫🇮",
        Regex("siauliai|vilnius|lithuania|литв|вильнюс", RegexOption.IGNORE_CASE) to "🇱🇹",
        Regex("warsaw|gdansk|poland|польш|варшав", RegexOption.IGNORE_CASE) to "🇵🇱",
        Regex("manassas|ashburn|new york|los angeles|dallas|miami|seattle|chicago|united states|\\busa\\b|сша", RegexOption.IGNORE_CASE) to "🇺🇸",
        Regex("almaty|astana|kazakhstan|казахстан|алмат", RegexOption.IGNORE_CASE) to "🇰🇿",
        Regex("tokyo|osaka|japan|япони|токио", RegexOption.IGNORE_CASE) to "🇯🇵",
        Regex("singapore|сингапур", RegexOption.IGNORE_CASE) to "🇸🇬",
        Regex("istanbul|ankara|turkey|turkiye|турци|стамбул", RegexOption.IGNORE_CASE) to "🇹🇷",
        Regex("paris|marseille|france|франци|париж", RegexOption.IGNORE_CASE) to "🇫🇷",
        Regex("zurich|geneva|switzerland|швейцари|цюрих", RegexOption.IGNORE_CASE) to "🇨🇭",
        Regex("vienna|austria|австри", RegexOption.IGNORE_CASE) to "🇦🇹",
        Regex("riga|latvia|латви", RegexOption.IGNORE_CASE) to "🇱🇻",
        Regex("tallinn|estonia|эстони", RegexOption.IGNORE_CASE) to "🇪🇪",
        Regex("prague|czech|чехи", RegexOption.IGNORE_CASE) to "🇨🇿",
        Regex("moscow|russia|росси|москв", RegexOption.IGNORE_CASE) to "🇷🇺",
        Regex("kyiv|kiev|ukraine|украин", RegexOption.IGNORE_CASE) to "🇺🇦",
        Regex("dubai|uae|эмират", RegexOption.IGNORE_CASE) to "🇦🇪",
        Regex("toronto|montreal|canada|канад", RegexOption.IGNORE_CASE) to "🇨🇦",
        Regex("milan|rome|italy|итали", RegexOption.IGNORE_CASE) to "🇮🇹",
        Regex("madrid|barcelona|spain|испани", RegexOption.IGNORE_CASE) to "🇪🇸",
        Regex("oslo|norway|норвеги", RegexOption.IGNORE_CASE) to "🇳🇴",
        Regex("tbilisi|georgia|грузи", RegexOption.IGNORE_CASE) to "🇬🇪",
        Regex("yerevan|armenia|армени", RegexOption.IGNORE_CASE) to "🇦🇲",
        Regex("minsk|belarus|беларус", RegexOption.IGNORE_CASE) to "🇧🇾",
        Regex("israel|израил", RegexOption.IGNORE_CASE) to "🇮🇱"
    )

    private fun hasRegionalFlag(text: String): Boolean {
        var i = 0
        while (i < text.length) {
            val cp = text.codePointAt(i)
            if (cp in 0x1F1E6..0x1F1FF) return true
            i += Character.charCount(cp)
        }
        return false
    }

    private fun isoToFlag(code: String): String {
        val u = code.uppercase()
        if (u.length != 2 || u[0] !in 'A'..'Z' || u[1] !in 'A'..'Z') return "🌐"
        val first = Character.toChars(0x1F1E6 + (u[0] - 'A'))
        val second = Character.toChars(0x1F1E6 + (u[1] - 'A'))
        return String(first) + String(second)
    }

    private val prefixRegex = Regex("^[\\[(\\s]*([A-Z]{2})(?=[\\s\\])\\-/:|])")
    private val cache = java.util.concurrent.ConcurrentHashMap<String, String>()

    fun decorate(name: String): String {
        if (name.isBlank()) return name
        cache[name]?.let { return it }
        val result = when {
            hasRegionalFlag(name) -> name
            else -> {
                val prefix = prefixRegex.find(name)
                if (prefix != null) {
                    "${isoToFlag(prefix.groupValues[1])} $name"
                } else {
                    hints.firstOrNull { (rx, _) -> rx.containsMatchIn(name) }
                        ?.let { (_, flag) -> "$flag $name" }
                        ?: "🌐 $name"
                }
            }
        }
        cache[name] = result
        return result
    }
}
