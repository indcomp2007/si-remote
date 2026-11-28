import 'package:flutter/material.dart';

const Color kAccent = Color(0xFF1B5E9E);

/// The light colours are the approved phone boards' tokens; the dark theme follows the same seed colour.
ThemeData buildTheme(Brightness brightness) {
  var scheme = ColorScheme.fromSeed(seedColor: kAccent, brightness: brightness);
  if (brightness == Brightness.light) {
    scheme = scheme.copyWith(
      primary: kAccent,
      onPrimary: const Color(0xFFFFFFFF),
      primaryContainer: const Color(0xFFD3E4FF),
      onPrimaryContainer: const Color(0xFF001C38),
      secondaryContainer: const Color(0xFFD7E3F8),
      onSecondaryContainer: const Color(0xFF101C2B),
      surface: const Color(0xFFF8F9FF),
      onSurface: const Color(0xFF191C20),
      onSurfaceVariant: const Color(0xFF43474E),
      outline: const Color(0xFF73777F),
      outlineVariant: const Color(0xFFC3C6CF),
      surfaceContainerLow: const Color(0xFFF2F3FA),
      surfaceContainer: const Color(0xFFF2F3FA),
      surfaceContainerHighest: const Color(0xFFE1E2E9),
      error: const Color(0xFFB42318),
    );
  }
  return ThemeData(
    colorScheme: scheme,
    visualDensity: VisualDensity.adaptivePlatformDensity,
    // The boards' buttons are 48 px high.
    filledButtonTheme: FilledButtonThemeData(style: FilledButton.styleFrom(minimumSize: const Size(64, 48))),
    outlinedButtonTheme: OutlinedButtonThemeData(style: OutlinedButton.styleFrom(minimumSize: const Size(64, 48))),
    textButtonTheme: TextButtonThemeData(style: TextButton.styleFrom(minimumSize: const Size(48, 48))),
  );
}

/// Status colours that stay readable in both the light and the dark theme.
class Tones {
  static bool _dark(BuildContext context) => Theme.of(context).brightness == Brightness.dark;

  static Color ok(BuildContext context) => _dark(context) ? const Color(0xFF5BD18A) : const Color(0xFF1E7A46);

  static Color warn(BuildContext context) => _dark(context) ? const Color(0xFFF2B84B) : const Color(0xFF9A5B00);

  static Color bad(BuildContext context) => _dark(context) ? const Color(0xFFFF8A80) : const Color(0xFFB42318);
}

/// The soft colour pairs of the boards' pills and status cards.
enum Tone { green, amber, blue, grey, red }

class ToneColors {
  const ToneColors({required this.back, required this.fore, required this.line});

  final Color back;
  final Color fore;
  final Color line;

  static ToneColors of(BuildContext context, Tone tone) {
    final dark = Theme.of(context).brightness == Brightness.dark;
    switch (tone) {
      case Tone.green:
        return dark
            ? const ToneColors(back: Color(0xFF173023), fore: Color(0xFF8FD9AE), line: Color(0xFF2E5C40))
            : const ToneColors(back: Color(0xFFE3F2E9), fore: Color(0xFF1E5E38), line: Color(0xFFB3D6C0));
      case Tone.amber:
        return dark
            ? const ToneColors(back: Color(0xFF33290F), fore: Color(0xFFF2C46B), line: Color(0xFF6B5320))
            : const ToneColors(back: Color(0xFFFBF3E4), fore: Color(0xFF5A3A00), line: Color(0xFFE8CE9A));
      case Tone.blue:
        return dark
            ? const ToneColors(back: Color(0xFF1D2C3C), fore: Color(0xFFA9CBF0), line: Color(0xFF34506E))
            : const ToneColors(back: Color(0xFFEAF1F8), fore: Color(0xFF123F6B), line: Color(0xFFC3D6EA));
      case Tone.grey:
        return dark
            ? const ToneColors(back: Color(0xFF2B2F35), fore: Color(0xFFC3C6CF), line: Color(0xFF43474E))
            : const ToneColors(back: Color(0xFFE6E8EE), fore: Color(0xFF43474E), line: Color(0xFFC3C6CF));
      case Tone.red:
        return dark
            ? const ToneColors(back: Color(0xFF3A1B18), fore: Color(0xFFFFB4A9), line: Color(0xFF6B2C26))
            : const ToneColors(back: Color(0xFFFBEAE8), fore: Color(0xFF9F1C12), line: Color(0xFFE6B3AC));
    }
  }
}

const TextStyle kMono = TextStyle(
  fontFamily: 'monospace',
  fontFamilyFallback: <String>['Menlo', 'Courier'],
  fontSize: 13,
);
