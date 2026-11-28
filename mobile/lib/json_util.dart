/// Small, forgiving readers for the service's JSON: a missing or odd field gives an empty value instead of an error.
typedef Json = Map<String, dynamic>;

/// The map inside [v], or an empty map when [v] is anything else.
Json asJson(dynamic v) => v is Map<String, dynamic> ? v : <String, dynamic>{};

String str(Json? m, String key) {
  final v = m?[key];
  return v is String ? v : '';
}

int? intOrNull(Json? m, String key) {
  final v = m?[key];
  return v is num ? v.toInt() : null;
}

int intOr0(Json? m, String key) => intOrNull(m, key) ?? 0;

double? dbl(Json? m, String key) {
  final v = m?[key];
  return v is num ? v.toDouble() : null;
}

bool flag(Json? m, String key) => m?[key] == true;

/// [key] as a bool, or [fallback] when it is missing or not a bool (for switches that are on unless they were turned off).
bool flagOr(Json? m, String key, bool fallback) {
  final v = m?[key];
  return v is bool ? v : fallback;
}

Json? obj(Json? m, String key) {
  final v = m?[key];
  return v is Map<String, dynamic> ? v : null;
}

/// The objects inside a JSON array; anything else in it is skipped.
List<Json> items(dynamic v) => v is List ? v.whereType<Map<String, dynamic>>().toList() : <Json>[];

/// The strings inside the array [key]; anything else in it is skipped.
List<String> strs(Json? m, String key) {
  final v = m?[key];
  return v is List ? v.whereType<String>().toList() : <String>[];
}

/// A point in time, in this phone's local time. The server's monitor sends ISO 8601 text (usually with its offset,
/// e.g. 2026-10-24T09:13:00.123+05:30); the service sends milliseconds since 1970. Anything else gives null.
DateTime? timeOf(Json? m, String key) {
  final v = m?[key];
  if (v is String && v.isNotEmpty) return DateTime.tryParse(v)?.toLocal();
  if (v is num && v > 0) return DateTime.fromMillisecondsSinceEpoch(v.toInt());
  return null;
}
