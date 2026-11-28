import 'package:flutter/material.dart';
import 'package:flutter/services.dart';

import 'api.dart';
import 'format.dart';
import 'session.dart';
import 'theme.dart';

/// A short message at the bottom of the screen.
void showMessage(BuildContext context, String text, {bool error = false}) {
  final messenger = ScaffoldMessenger.of(context);
  final scheme = Theme.of(context).colorScheme;
  messenger.hideCurrentSnackBar();
  messenger.showSnackBar(
    SnackBar(
      content: Text(text, style: error ? TextStyle(color: scheme.onError) : null),
      backgroundColor: error ? scheme.error : null,
      behavior: SnackBarBehavior.floating,
      duration: Duration(seconds: error ? 6 : 3),
    ),
  );
}

/// Runs one call to the service. A problem is shown in a message and null is returned.
/// If the service says this phone is no longer signed in, the sign-in screen comes back.
Future<T?> runApi<T>(BuildContext context, Session session, Future<T> Function() call) async {
  try {
    return await call();
  } on ApiException catch (e) {
    if (session.handleError(e)) return null;
    if (context.mounted) showMessage(context, e.message, error: true);
    return null;
  } catch (e) {
    if (context.mounted) showMessage(context, 'Something went wrong: $e', error: true);
    return null;
  }
}

Future<bool> confirm(
  BuildContext context, {
  required String title,
  required String message,
  String confirmLabel = 'OK',
  bool danger = false,
}) async {
  final result = await showDialog<bool>(
    context: context,
    builder: (ctx) => AlertDialog(
      title: Text(title),
      content: Text(message),
      actions: [
        TextButton(onPressed: () => Navigator.of(ctx).pop(false), child: const Text('Cancel')),
        FilledButton(
          style: danger ? FilledButton.styleFrom(backgroundColor: Theme.of(ctx).colorScheme.error, foregroundColor: Theme.of(ctx).colorScheme.onError) : null,
          onPressed: () => Navigator.of(ctx).pop(true),
          child: Text(confirmLabel),
        ),
      ],
    ),
  );
  return result ?? false;
}

/// Asks for one line of text. Returns null when cancelled.
Future<String?> askText(
  BuildContext context, {
  required String title,
  required String label,
  String? message,
  String initial = '',
  String confirmLabel = 'OK',
}) {
  final controller = TextEditingController(text: initial);
  return showDialog<String>(
    context: context,
    builder: (ctx) => AlertDialog(
      title: Text(title),
      content: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          if (message != null) ...[Text(message), const SizedBox(height: 12)],
          TextField(controller: controller, autofocus: true, decoration: InputDecoration(labelText: label)),
        ],
      ),
      actions: [
        TextButton(onPressed: () => Navigator.of(ctx).pop(), child: const Text('Cancel')),
        FilledButton(onPressed: () => Navigator.of(ctx).pop(controller.text), child: Text(confirmLabel)),
      ],
    ),
  );
}

Future<void> copyText(BuildContext context, String text, String done) async {
  await Clipboard.setData(ClipboardData(text: text));
  if (context.mounted) showMessage(context, done);
}

/// Signs this phone out, after asking. Used by Devices and by "Sign out" inside the admin window page.
Future<void> signOutPhone(BuildContext context, Session session) async {
  final go = await confirm(
    context,
    title: 'Sign out of this phone?',
    message: 'This phone is removed from the device list. To use the app again you need a new pairing code.',
    confirmLabel: 'Sign out',
    danger: true,
  );
  if (!go || !context.mounted) return;
  try {
    await session.signOut();
  } on ApiException catch (e) {
    if (!context.mounted) return;
    final here = await confirm(
      context,
      title: 'Could not reach the service',
      message: '${e.message}\n\nSign out on this phone only? It stays in the device list until someone removes it there.',
      confirmLabel: 'Sign out here',
      danger: true,
    );
    if (here) await session.forgetHere();
  }
}

/// Upper-cases and lays out a pairing code as ABCD-EFGH while it is typed.
class CodeFormatter extends TextInputFormatter {
  @override
  TextEditingValue formatEditUpdate(TextEditingValue oldValue, TextEditingValue newValue) {
    final text = showCode(cleanCode(newValue.text));
    return TextEditingValue(text: text, selection: TextSelection.collapsed(offset: text.length));
  }
}

class StatusPill extends StatelessWidget {
  const StatusPill({super.key, required this.text, required this.color});

  final String text;
  final Color color;

  @override
  Widget build(BuildContext context) {
    return Container(
      padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 3),
      decoration: BoxDecoration(color: color.withAlpha(36), borderRadius: BorderRadius.circular(20)),
      child: Row(
        mainAxisSize: MainAxisSize.min,
        children: [
          Container(width: 7, height: 7, decoration: BoxDecoration(color: color, shape: BoxShape.circle)),
          const SizedBox(width: 6),
          Text(text, style: TextStyle(color: color, fontSize: 12, fontWeight: FontWeight.w600)),
        ],
      ),
    );
  }
}

/// A thin usage bar with a label, for use inside a Row (it takes an equal share of the width).
class Meter extends StatelessWidget {
  const Meter({super.key, required this.label, required this.value});

  final String label;
  final double? value;

  @override
  Widget build(BuildContext context) {
    final v = value;
    final scheme = Theme.of(context).colorScheme;
    Color color = scheme.primary;
    if (v == null) {
      color = scheme.outline;
    } else if (v >= 90) {
      color = Tones.bad(context);
    } else if (v >= 80) {
      color = Tones.warn(context);
    }
    final shown = v == null ? '—' : '${v.round()}%';
    final fill = v == null ? 0.0 : (v / 100).clamp(0.0, 1.0).toDouble();
    return Expanded(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text('$label $shown', style: TextStyle(fontSize: 12, color: scheme.onSurfaceVariant)),
          const SizedBox(height: 4),
          ClipRRect(
            borderRadius: BorderRadius.circular(3),
            child: LinearProgressIndicator(value: fill, minHeight: 6, color: color, backgroundColor: scheme.surfaceContainerHighest),
          ),
        ],
      ),
    );
  }
}

class ErrorBox extends StatelessWidget {
  const ErrorBox({super.key, required this.message, required this.onRetry});

  final String message;
  final VoidCallback onRetry;

  @override
  Widget build(BuildContext context) {
    return Center(
      child: Padding(
        padding: const EdgeInsets.all(24),
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            Icon(Icons.cloud_off_outlined, size: 40, color: Theme.of(context).colorScheme.outline),
            const SizedBox(height: 12),
            Text(message, textAlign: TextAlign.center),
            const SizedBox(height: 16),
            FilledButton.tonal(onPressed: onRetry, child: const Text('Try again')),
          ],
        ),
      ),
    );
  }
}

/// Shown instead of a 1.6 page when the server's SI Remote is too old to answer it.
class NeedsUpdateBox extends StatelessWidget {
  const NeedsUpdateBox({super.key, required this.onRetry});

  final VoidCallback onRetry;

  @override
  Widget build(BuildContext context) {
    return Center(
      child: Padding(
        padding: const EdgeInsets.all(24),
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            Icon(Icons.system_update, size: 40, color: Theme.of(context).colorScheme.outline),
            const SizedBox(height: 12),
            const Text(kNeedsUpdate, textAlign: TextAlign.center),
            const SizedBox(height: 16),
            FilledButton.tonal(onPressed: onRetry, child: const Text('Check again')),
          ],
        ),
      ),
    );
  }
}

/// A line above data that is still shown although the latest refresh did not work.
class StaleBanner extends StatelessWidget {
  const StaleBanner({super.key, required this.message, required this.onRetry});

  final String message;
  final VoidCallback onRetry;

  @override
  Widget build(BuildContext context) {
    final c = ToneColors.of(context, Tone.amber);
    return Container(
      margin: const EdgeInsets.only(bottom: 8),
      padding: const EdgeInsets.fromLTRB(14, 4, 4, 4),
      decoration: BoxDecoration(color: c.back, border: Border.all(color: c.line), borderRadius: BorderRadius.circular(12)),
      child: Row(
        children: [
          Expanded(child: Text(message, style: TextStyle(color: c.fore, fontSize: 13))),
          TextButton(onPressed: onRetry, child: const Text('Try again')),
        ],
      ),
    );
  }
}

class InfoRow extends StatelessWidget {
  const InfoRow({super.key, required this.label, required this.value, this.mono = false});

  final String label;
  final String value;
  final bool mono;

  @override
  Widget build(BuildContext context) {
    final muted = TextStyle(color: Theme.of(context).colorScheme.onSurfaceVariant);
    return Padding(
      padding: const EdgeInsets.symmetric(vertical: 6),
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          SizedBox(width: 128, child: Text(label, style: muted)),
          Expanded(child: SelectableText(value, style: mono ? kMono : null)),
        ],
      ),
    );
  }
}

class EmptyNote extends StatelessWidget {
  const EmptyNote(this.text, {super.key});

  final String text;

  @override
  Widget build(BuildContext context) {
    return Padding(
      padding: const EdgeInsets.all(32),
      child: Center(
        child: Text(text, textAlign: TextAlign.center, style: TextStyle(color: Theme.of(context).colorScheme.onSurfaceVariant)),
      ),
    );
  }
}

// ───────────── 1.6: pieces of the phone boards ─────────────

/// A short coloured label (the boards' pills).
class Pill extends StatelessWidget {
  const Pill(this.text, {super.key, this.tone = Tone.grey});

  final String text;
  final Tone tone;

  @override
  Widget build(BuildContext context) {
    final c = ToneColors.of(context, tone);
    return Container(
      padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 3),
      decoration: BoxDecoration(color: c.back, borderRadius: BorderRadius.circular(12)),
      child: Text(
        text,
        maxLines: 1,
        overflow: TextOverflow.ellipsis,
        style: TextStyle(fontSize: 12, height: 16 / 12, fontWeight: FontWeight.w500, color: c.fore),
      ),
    );
  }
}

/// The blue heading above a group of settings.
class SectionTitle extends StatelessWidget {
  const SectionTitle(this.text, {super.key, this.top = 16, this.bottom = 8});

  final String text;
  final double top;
  final double bottom;

  @override
  Widget build(BuildContext context) {
    return Padding(
      padding: EdgeInsets.fromLTRB(4, top, 4, bottom),
      child: Text(
        text,
        style: TextStyle(fontSize: 14, height: 20 / 14, fontWeight: FontWeight.w500, color: Theme.of(context).colorScheme.primary),
      ),
    );
  }
}

/// Grey text that explains a group of settings.
class HelpText extends StatelessWidget {
  const HelpText(this.text, {super.key, this.padding = const EdgeInsets.fromLTRB(4, 8, 4, 0), this.size = 14, this.color});

  final String text;
  final EdgeInsets padding;
  final double size;

  /// Instead of the usual grey (for a warning).
  final Color? color;

  @override
  Widget build(BuildContext context) {
    return Padding(
      padding: padding,
      child: Text(text, style: TextStyle(fontSize: size, height: 1.4, color: color ?? Theme.of(context).colorScheme.onSurfaceVariant)),
    );
  }
}

/// A coloured box with a hint ([tone] null: the boards' light blue hint).
class NoteBox extends StatelessWidget {
  const NoteBox(this.text, {super.key, this.tone});

  final String text;
  final Tone? tone;

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final t = tone;
    final c = t == null ? null : ToneColors.of(context, t);
    return Container(
      width: double.infinity,
      padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 12),
      decoration: BoxDecoration(color: c?.back ?? scheme.secondaryContainer, borderRadius: BorderRadius.circular(8)),
      child: Text(text, style: TextStyle(fontSize: 13, height: 18 / 13, color: c?.fore ?? scheme.onSecondaryContainer)),
    );
  }
}

/// One of the choices of a [SegmentedChoice] or a [SelectButton].
class Choice<T> {
  const Choice(this.value, this.label);

  final T value;
  final String label;
}

/// Two or three choices side by side in a rounded frame, the chosen one tinted and ticked.
class SegmentedChoice<T> extends StatelessWidget {
  const SegmentedChoice({super.key, required this.choices, required this.value, required this.onChanged});

  final List<Choice<T>> choices;
  final T value;

  /// Null: shown, but cannot be changed.
  final ValueChanged<T>? onChanged;

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final change = onChanged;
    final parts = <Widget>[];
    for (var i = 0; i < choices.length; i++) {
      final c = choices[i];
      final on = c.value == value;
      if (i > 0) parts.add(Container(width: 1, color: scheme.outline));
      parts.add(
        Expanded(
          child: Semantics(
            selected: on,
            button: true,
            child: Material(
              color: on ? scheme.secondaryContainer : Colors.transparent,
              child: InkWell(
                onTap: change == null || on ? null : () => change(c.value),
                child: Padding(
                  padding: const EdgeInsets.symmetric(horizontal: 8),
                  child: Row(
                    mainAxisAlignment: MainAxisAlignment.center,
                    children: [
                      if (on) ...[
                        Icon(Icons.check, size: 18, color: scheme.onSecondaryContainer),
                        const SizedBox(width: 8),
                      ],
                      Flexible(
                        child: Text(
                          c.label,
                          maxLines: 1,
                          overflow: TextOverflow.ellipsis,
                          style: TextStyle(fontSize: 14, fontWeight: FontWeight.w500, color: on ? scheme.onSecondaryContainer : scheme.onSurface),
                        ),
                      ),
                    ],
                  ),
                ),
              ),
            ),
          ),
        ),
      );
    }
    return Container(
      height: 44,
      decoration: BoxDecoration(border: Border.all(color: scheme.outline), borderRadius: BorderRadius.circular(22)),
      child: ClipRRect(
        borderRadius: BorderRadius.circular(21),
        child: Row(crossAxisAlignment: CrossAxisAlignment.stretch, children: parts),
      ),
    );
  }
}

/// A rounded outlined button that shows the current choice and opens a menu of [choices].
/// Choice values must not be null (a menu treats null as "nothing chosen").
class SelectButton<T> extends StatelessWidget {
  const SelectButton({
    super.key,
    required this.label,
    required this.choices,
    required this.onSelected,
    this.current,
    this.enabled = true,
    this.maxWidth = 200,
  });

  final String label;
  final List<Choice<T>> choices;
  final ValueChanged<T> onSelected;

  /// The value that is chosen now (highlighted in the menu).
  final T? current;
  final bool enabled;
  final double maxWidth;

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final ink = enabled ? scheme.onSurface : scheme.outline;
    return PopupMenuButton<T>(
      enabled: enabled,
      initialValue: current,
      onSelected: onSelected,
      itemBuilder: (BuildContext context) => <PopupMenuEntry<T>>[
        for (final c in choices) PopupMenuItem<T>(value: c.value, child: Text(c.label)),
      ],
      child: Container(
        height: 44,
        padding: const EdgeInsets.symmetric(horizontal: 14),
        decoration: BoxDecoration(
          border: Border.all(color: enabled ? scheme.outline : scheme.outlineVariant),
          borderRadius: BorderRadius.circular(22),
        ),
        child: Row(
          mainAxisSize: MainAxisSize.min,
          children: [
            ConstrainedBox(
              constraints: BoxConstraints(maxWidth: maxWidth),
              child: Text(label, maxLines: 1, overflow: TextOverflow.ellipsis, style: TextStyle(fontWeight: FontWeight.w500, color: ink)),
            ),
            const SizedBox(width: 8),
            Icon(Icons.keyboard_arrow_down, size: 18, color: ink),
          ],
        ),
      ),
    );
  }
}

/// A label on the left and a control on the right, inside a card (the boards' ".sel" rows).
class LabelRow extends StatelessWidget {
  const LabelRow({super.key, required this.label, required this.child});

  final String label;
  final Widget child;

  @override
  Widget build(BuildContext context) {
    return ConstrainedBox(
      constraints: const BoxConstraints(minHeight: 56),
      child: Padding(
        padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 6),
        child: Row(
          children: [
            Expanded(child: Text(label, style: TextStyle(color: Theme.of(context).colorScheme.onSurfaceVariant))),
            const SizedBox(width: 8),
            child,
          ],
        ),
      ),
    );
  }
}

/// A thin line between the rows of a card.
class RowDivider extends StatelessWidget {
  const RowDivider({super.key});

  @override
  Widget build(BuildContext context) {
    return Divider(height: 1, thickness: 1, color: Theme.of(context).colorScheme.surfaceContainerHighest);
  }
}

/// A card that opens a page: title, a summary under it, an arrow (the boards' ".nav").
class NavCard extends StatelessWidget {
  const NavCard({super.key, required this.title, required this.subtitle, required this.onTap, this.extra});

  final String title;
  final String subtitle;
  final VoidCallback? onTap;

  /// Shown under the summary (for example a "controlled by domain policy" pill).
  final Widget? extra;

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final more = extra;
    return Card(
      margin: const EdgeInsets.only(bottom: 8),
      clipBehavior: Clip.antiAlias,
      child: InkWell(
        onTap: onTap,
        child: ConstrainedBox(
          constraints: const BoxConstraints(minHeight: 72),
          child: Padding(
            padding: const EdgeInsets.fromLTRB(16, 10, 12, 10),
            child: Row(
              children: [
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    mainAxisSize: MainAxisSize.min,
                    children: [
                      Text(title, style: const TextStyle(fontSize: 16, height: 24 / 16)),
                      Text(subtitle, style: TextStyle(fontSize: 13, height: 18 / 13, color: scheme.onSurfaceVariant)),
                      if (more != null) Padding(padding: const EdgeInsets.only(top: 6), child: more),
                    ],
                  ),
                ),
                const SizedBox(width: 8),
                Icon(Icons.chevron_right, color: scheme.onSurfaceVariant),
              ],
            ),
          ),
        ),
      ),
    );
  }
}

/// A round badge with someone's initial (or an icon).
class Avatar extends StatelessWidget {
  const Avatar(this.name, {super.key, this.size = 40, this.icon});

  final String name;
  final double size;
  final IconData? icon;

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    return Container(
      width: size,
      height: size,
      alignment: Alignment.center,
      decoration: BoxDecoration(color: scheme.primaryContainer, shape: BoxShape.circle),
      child: icon != null
          ? Icon(icon, size: size * 0.45, color: scheme.onPrimaryContainer)
          : Text(initialOf(name), style: TextStyle(fontSize: size * 0.4, fontWeight: FontWeight.w500, color: scheme.onPrimaryContainer)),
    );
  }
}

/// One choice in a sheet, with a round mark (the boards' radio rows).
class RadioRow extends StatelessWidget {
  const RadioRow({super.key, required this.title, required this.subtitle, required this.selected, required this.onTap});

  final String title;
  final String subtitle;
  final bool selected;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final mark = selected ? scheme.primary : scheme.onSurfaceVariant;
    return Semantics(
      inMutuallyExclusiveGroup: true,
      checked: selected,
      child: InkWell(
        onTap: onTap,
        child: ConstrainedBox(
          constraints: const BoxConstraints(minHeight: 64),
          child: Padding(
            padding: const EdgeInsets.symmetric(vertical: 10),
            child: Row(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Padding(
                  padding: const EdgeInsets.only(top: 2),
                  child: Container(
                    width: 20,
                    height: 20,
                    alignment: Alignment.center,
                    decoration: BoxDecoration(shape: BoxShape.circle, border: Border.all(color: mark, width: 2)),
                    child: selected
                        ? Container(width: 10, height: 10, decoration: BoxDecoration(color: scheme.primary, shape: BoxShape.circle))
                        : null,
                  ),
                ),
                const SizedBox(width: 16),
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Text(title, style: const TextStyle(fontSize: 16, height: 24 / 16)),
                      Text(subtitle, style: TextStyle(fontSize: 14, height: 20 / 14, color: scheme.onSurfaceVariant)),
                    ],
                  ),
                ),
              ],
            ),
          ),
        ),
      ),
    );
  }
}

/// Opens a bottom sheet the way the boards draw one: a drag handle, rounded top corners, and room for the keyboard.
Future<T?> showSheet<T>(BuildContext context, WidgetBuilder builder) {
  return showModalBottomSheet<T>(
    context: context,
    isScrollControlled: true,
    useSafeArea: true,
    showDragHandle: true,
    builder: (BuildContext ctx) => Padding(
      padding: EdgeInsets.only(bottom: MediaQuery.of(ctx).viewInsets.bottom),
      child: builder(ctx),
    ),
  );
}

/// The inside of a sheet: its title, what it says, and its buttons at the bottom right.
class SheetBody extends StatelessWidget {
  const SheetBody({super.key, required this.title, required this.content, required this.actions});

  final String title;
  final List<Widget> content;
  final List<Widget> actions;

  @override
  Widget build(BuildContext context) {
    return SingleChildScrollView(
      padding: const EdgeInsets.fromLTRB(24, 0, 24, 24),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Text(title, style: TextStyle(fontSize: 22, height: 28 / 22, color: Theme.of(context).colorScheme.onSurface)),
          const SizedBox(height: 8),
          ...content,
          const SizedBox(height: 8),
          Wrap(alignment: WrapAlignment.end, spacing: 8, runSpacing: 8, children: actions),
        ],
      ),
    );
  }
}
