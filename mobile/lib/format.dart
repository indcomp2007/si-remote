import 'api.dart' show ApiException;
import 'config.dart';
import 'models.dart';

/// "provision.example.com/" or "https://provision.example.com" -> "https://provision.example.com".
/// Empty means the standard address. The service is only ever reached over https.
String normalizeBase(String text) {
  var b = text.trim();
  while (b.endsWith('/')) {
    b = b.substring(0, b.length - 1);
  }
  if (b.isEmpty) b = kDefaultBase;
  if (!b.contains('://')) b = 'https://$b';
  if (!b.startsWith('https://')) {
    throw const ApiException(0, 'The service address must be a secure (https) address.');
  }
  return b;
}

/// "5 min ago", "3 h ago", "never".
String ago(int? ms) {
  if (ms == null || ms <= 0) return 'never';
  final seconds = (nowMs() - ms) ~/ 1000;
  if (seconds < 45) return 'just now';
  if (seconds < 3600) {
    final minutes = seconds ~/ 60;
    return '${minutes < 1 ? 1 : minutes} min ago';
  }
  if (seconds < 86400) return '${seconds ~/ 3600} h ago';
  return '${seconds ~/ 86400} d ago';
}

/// "just now", "3 minutes ago", "2 hours ago", "yesterday", "5 days ago" ("never" for null).
String agoText(DateTime? t) {
  if (t == null) return 'never';
  final seconds = DateTime.now().difference(t).inSeconds;
  if (seconds < 45) return 'just now';
  if (seconds < 3600) {
    final minutes = seconds ~/ 60;
    return minutes <= 1 ? '1 minute ago' : '$minutes minutes ago';
  }
  if (seconds < 86400) {
    final hours = seconds ~/ 3600;
    return hours == 1 ? '1 hour ago' : '$hours hours ago';
  }
  if (seconds < 2 * 86400) return 'yesterday';
  return '${seconds ~/ 86400} days ago';
}

/// [agoText] for a time the service sends as milliseconds since 1970.
String agoMs(int? ms) => agoText(ms == null || ms <= 0 ? null : DateTime.fromMillisecondsSinceEpoch(ms));

const List<String> _months = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];

String _two(int v) => v.toString().padLeft(2, '0');

/// Local date and time, e.g. "21 Oct 2026, 14:05".
String when(int? ms) {
  if (ms == null || ms <= 0) return '—';
  final d = DateTime.fromMillisecondsSinceEpoch(ms);
  return '${d.day} ${_months[d.month - 1]} ${d.year}, ${_two(d.hour)}:${_two(d.minute)}';
}

/// "6:13 pm", the way SI Remote writes times for people.
String clock(DateTime t) {
  final h = t.hour % 12 == 0 ? 12 : t.hour % 12;
  return '$h:${_two(t.minute)} ${t.hour < 12 ? 'am' : 'pm'}';
}

/// "19:00" -> "7:00 pm". Anything that is not a time is returned as it is.
String clockText(String hhmm) {
  final parts = hhmm.split(':');
  if (parts.length != 2) return hhmm;
  final h = int.tryParse(parts[0]);
  final m = int.tryParse(parts[1]);
  if (h == null || m == null || h < 0 || h > 23 || m < 0 || m > 59) return hhmm;
  return clock(DateTime(2000, 1, 1, h, m));
}

/// "6:13 pm" today, "yesterday, 6:13 pm", or "12 Oct, 6:13 pm" ("—" for null).
String dayClock(DateTime? t) {
  if (t == null) return '—';
  final now = DateTime.now();
  final today = DateTime(now.year, now.month, now.day);
  final day = DateTime(t.year, t.month, t.day);
  final days = today.difference(day).inDays;
  if (days == 0) return clock(t);
  if (days == 1) return 'yesterday, ${clock(t)}';
  return '${t.day} ${_months[t.month - 1]}, ${clock(t)}';
}

/// "12 Oct" (with the year when it is not this year).
String dayText(DateTime t) {
  final now = DateTime.now();
  return t.year == now.year ? '${t.day} ${_months[t.month - 1]}' : '${t.day} ${_months[t.month - 1]} ${t.year}';
}

/// 4812 -> "4,812".
String grouped(int n) {
  final digits = n.abs().toString();
  final out = StringBuffer(n < 0 ? '-' : '');
  for (var i = 0; i < digits.length; i++) {
    if (i > 0 && (digits.length - i) % 3 == 0) out.write(',');
    out.write(digits[i]);
  }
  return out.toString();
}

const List<String> kDayNames = ['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun'];

/// [true,true,true,true,true,true,false] -> "Mon to Sat"; [true,false,true,false,true,false,false] -> "Mon, Wed and Fri".
String daysText(List<bool> days) {
  final on = <int>[for (var i = 0; i < days.length && i < 7; i++) if (days[i]) i];
  if (on.isEmpty) return 'No days';
  if (on.length == 7) return 'Every day';
  final run = on.last - on.first + 1 == on.length;
  if (run && on.length >= 3) return '${kDayNames[on.first]} to ${kDayNames[on.last]}';
  final names = <String>[for (final i in on) kDayNames[i]];
  if (names.length == 1) return names.first;
  return '${names.sublist(0, names.length - 1).join(', ')} and ${names.last}';
}

/// "a, b and c" (at most [max] names, then "and 2 more").
String listText(List<String> names, {int max = 3}) {
  if (names.isEmpty) return '';
  if (names.length == 1) return names.first;
  if (names.length > max) return '${names.take(max).join(', ')} and ${names.length - max} more';
  return '${names.sublist(0, names.length - 1).join(', ')} and ${names.last}';
}

String percent(double? v) => v == null ? '—' : '${v.round()}%';

/// Letters and digits only, upper case: what the service compares.
String cleanCode(String text) => text.toUpperCase().replaceAll(RegExp(r'[^A-Z0-9]'), '');

/// "ABCDEFGH" -> "ABCD-EFGH".
String showCode(String clean) {
  final c = clean.length > 8 ? clean.substring(0, 8) : clean;
  return c.length > 4 ? '${c.substring(0, 4)}-${c.substring(4)}' : c;
}

String plural(int n, String one, String many) => n == 1 ? '1 $one' : '$n $many';

/// Initial letter for an avatar ("?" when there is none).
String initialOf(String name) {
  final t = name.trim();
  return t.isEmpty ? '?' : t.substring(0, 1).toUpperCase();
}

/// One or two letters for a program's tile when the server did not send any: "Tally Prime" -> "TP", "Notepad" -> "No".
String tileLetters(String name) {
  final words = name.trim().split(RegExp(r'\s+')).where((String w) => w.isNotEmpty).toList();
  if (words.isEmpty) return '?';
  if (words.length >= 2) return '${words[0].substring(0, 1).toUpperCase()}${words[1].substring(0, 1).toUpperCase()}';
  final w = words.first;
  return w.length == 1 ? w.toUpperCase() : '${w.substring(0, 1).toUpperCase()}${w.substring(1, 2).toLowerCase()}';
}

/// allow, ro, block -> "Allow", "Read only", "Block".
String usbLabel(String mode) {
  if (mode == 'ro') return 'Read only';
  if (mode == 'block') return 'Block';
  return 'Allow';
}

/// A copy-and-paste level (0 off … 5 everything) in words.
String clipName(int level) {
  switch (level) {
    case 0:
      return 'Off';
    case 1:
      return 'Text only';
    case 2:
      return 'Text and images';
    case 3:
      return 'Text, images and rich text';
    case 4:
      return 'Text, images, rich text and web content';
    default:
      return 'Everything';
  }
}
