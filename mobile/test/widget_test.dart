import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';

import 'package:si_remote_admin/api.dart';
import 'package:si_remote_admin/config.dart';
import 'package:si_remote_admin/format.dart';
import 'package:si_remote_admin/json_util.dart';
import 'package:si_remote_admin/models.dart';
import 'package:si_remote_admin/screens/person_screen.dart';
import 'package:si_remote_admin/theme.dart';
import 'package:si_remote_admin/widgets.dart';

void main() {
  group('pairing code', () {
    test('cleanCode keeps letters and digits, in upper case', () {
      expect(cleanCode('ab-cd 12!'), 'ABCD12');
    });

    test('showCode puts a dash in the middle', () {
      expect(showCode('ABCDEFGH'), 'ABCD-EFGH');
      expect(showCode('ABC'), 'ABC');
      expect(showCode('ABCDEFGHIJ'), 'ABCD-EFGH');
    });

    test('the input formatter lays the code out while it is typed', () {
      final result = CodeFormatter().formatEditUpdate(TextEditingValue.empty, const TextEditingValue(text: 'abcdef'));
      expect(result.text, 'ABCD-EF');
    });
  });

  group('service address', () {
    test('adds https and removes trailing slashes', () {
      expect(normalizeBase('example.com/'), 'https://example.com');
      expect(normalizeBase(' https://example.com// '), 'https://example.com');
    });

    test('an empty address means the standard one', () {
      expect(normalizeBase(''), kDefaultBase);
    });

    test('plain http is refused', () {
      expect(() => normalizeBase('http://example.com'), throwsA(isA<ApiException>()));
    });
  });

  group('json helpers', () {
    test('a missing or odd field gives an empty value', () {
      final j = <String, dynamic>{
        'a': 'x',
        'n': 3.0,
        'f': true,
        'o': <String, dynamic>{'k': 1},
        'l': <dynamic>['a', 1, 'b'],
      };
      expect(str(j, 'a'), 'x');
      expect(str(j, 'missing'), '');
      expect(str(j, 'n'), '');
      expect(intOrNull(j, 'n'), 3);
      expect(flag(j, 'f'), isTrue);
      expect(flagOr(j, 'missing', true), isTrue);
      expect(flagOr(j, 'f', false), isTrue);
      expect(obj(j, 'o')?['k'], 1);
      expect(items(<dynamic>[1, <String, dynamic>{'x': 1}, 'y']).length, 1);
      expect(strs(j, 'l'), <String>['a', 'b']);
      expect(asJson('nope'), isEmpty);
    });

    test('times from the monitor keep their offset; times from the service are milliseconds', () {
      final t = timeOf(<String, dynamic>{'t': '2026-10-24T09:13:00.000+05:30'}, 't');
      expect(t, isNotNull);
      expect(t!.isAtSameMomentAs(DateTime.utc(2026, 10, 24, 3, 43)), isTrue);
      expect(timeOf(<String, dynamic>{'t': 1000}, 't'), DateTime.fromMillisecondsSinceEpoch(1000));
      expect(timeOf(<String, dynamic>{'t': null}, 't'), isNull);
      expect(timeOf(<String, dynamic>{'t': 'not a time'}, 't'), isNull);
    });
  });

  group('formatting', () {
    test('ago, percent and plural', () {
      expect(ago(null), 'never');
      expect(ago(nowMs() - 10 * 60 * 1000), '10 min ago');
      expect(agoMs(nowMs() - 3 * 60 * 1000), '3 minutes ago');
      expect(agoText(DateTime.now().subtract(const Duration(hours: 30))), 'yesterday');
      expect(percent(41.6), '42%');
      expect(percent(null), '—');
      expect(plural(1, 'PC', 'PCs'), '1 PC');
      expect(plural(3, 'PC', 'PCs'), '3 PCs');
    });

    test('times, numbers and days the way the boards write them', () {
      expect(clock(DateTime(2026, 1, 1, 19, 0)), '7:00 pm');
      expect(clock(DateTime(2026, 1, 1, 0, 5)), '12:05 am');
      expect(clockText('09:00'), '9:00 am');
      expect(clockText('nonsense'), 'nonsense');
      expect(grouped(4812), '4,812');
      expect(grouped(1234567), '1,234,567');
      expect(grouped(312), '312');
      expect(daysText(<bool>[true, true, true, true, true, true, false]), 'Mon to Sat');
      expect(daysText(<bool>[true, false, true, false, true, false, false]), 'Mon, Wed and Fri');
      expect(daysText(<bool>[false, false, false, false, false, false, false]), 'No days');
      expect(listText(<String>['a', 'b', 'c', 'd'], max: 2), 'a, b and 2 more');
      expect(usbLabel('ro'), 'Read only');
      expect(usbLabel(''), 'Allow');
      expect(clipName(1), 'Text only');
      expect(clipName(5), 'Everything');
      expect(tileLetters('Tally Prime'), 'TP');
      expect(tileLetters('Notepad'), 'No');
    });
  });

  group('server data', () {
    test('a server is read from the console shape', () {
      final s = Server.fromJson(<String, dynamic>{
        'sub': 'abc',
        'hostname': 'abc.example.com',
        'label': 'Acme',
        'computer': 'SRV1',
        'ip': '1.2.3.4',
        'port': 3389,
        'lastSeen': nowMs() - 60000,
        'version': '1.6',
        'relay': true,
        'legacy': false,
        'needs16': false,
        'pcs': 3,
        'blockedPcs': 1,
        'admins': 2,
        'stats': <String, dynamic>{'cpu': 12.5, 'mem': 40, 'disk': 71, 'users': 2, 'failedToday': 4, 'port': 'open', 'link': 'up'},
      });
      expect(s.online, isTrue);
      expect(s.statusText, 'Online');
      expect(s.cpu, 12.5);
      expect(s.mem, 40.0);
      expect(s.users, 2);
      expect(s.failedToday, 4);
      expect(s.pcs, 3);
      expect(s.needs16, isFalse);
      expect(s.portState, 'open');
      expect(s.linkState, 'up');
      expect(s.name, 'Acme');
    });

    test('a server that has not reported for 15 minutes is offline; a version 1 server is old', () {
      final quiet = Server.fromJson(<String, dynamic>{'sub': 'a', 'lastSeen': nowMs() - 16 * 60 * 1000});
      expect(quiet.online, isFalse);
      expect(quiet.statusText, 'Offline');
      final old = Server.fromJson(<String, dynamic>{'sub': 'b', 'lastSeen': nowMs(), 'legacy': true});
      expect(old.online, isFalse);
      expect(old.statusText, 'Old version');
    });

    test('missing fields do not break anything; the name falls back to the computer, then the ID', () {
      final s = Server.fromJson(<String, dynamic>{});
      expect(s.label, '');
      expect(s.online, isFalse);
      expect(s.cpu, isNull);
      expect(s.needs16, isFalse);
      expect(Server.fromJson(<String, dynamic>{'sub': 'x', 'computer': 'SRV'}).name, 'SRV');
      expect(Server.fromJson(<String, dynamic>{'sub': 'x'}).name, 'x');
    });

    test('server details are read with their PCs, admins and activity', () {
      final d = ServerDetail.fromJson(<String, dynamic>{
        'server': <String, dynamic>{'sub': 'abc', 'label': 'Acme', 'enrollKey': 'KEY123'},
        'role': 'admin',
        'admins': [
          <String, dynamic>{'email': 'a@b.com', 'addedBy': 'c@d.com', 'addedAt': 1},
        ],
        'pcs': [
          <String, dynamic>{'id': 'x', 'pc': 'PC1', 'user': 'bob', 'status': 'blocked', 'usb': 'block', 'usbApplied': 'allow', 'clientVer': '1.6'},
        ],
        'audit': [
          <String, dynamic>{'at': 5, 'actor': 'a', 'action': 'PC blocked', 'detail': 'PC1'},
        ],
      });
      expect(d.enrollKey, 'KEY123');
      expect(d.role, 'admin');
      expect(d.admins.single.email, 'a@b.com');
      expect(d.pcs.single.blocked, isTrue);
      expect(d.pcs.single.usbMode, 'block');
      expect(d.pcs.single.usbWaiting, isTrue);
      expect(d.audit.single.action, 'PC blocked');
    });

    test('a PC from before 1.6 allows USB drives and is not waiting for anything', () {
      final pc = Pc.fromJson(<String, dynamic>{'id': 'y', 'pc': 'OLD-PC'});
      expect(pc.usbMode, 'allow');
      expect(pc.usbWaiting, isFalse);
      final changed = Pc.fromJson(<String, dynamic>{'id': 'z', 'pc': 'NEW', 'usb': 'ro', 'usbApplied': 'ro'});
      expect(changed.usbWaiting, isFalse);
    });
  });

  group('1.6 data from the server', () {
    test('the network list is read, and PC names are compared the way Windows does', () {
      final n = NetworkState.fromJson(<String, dynamic>{
        'subnet': '192.168.1.0/24',
        'scannedAt': '2026-10-24T09:13:00+05:30',
        'scanning': false,
        'devices': [
          <String, dynamic>{'id': 'f48e386b2055', 'name': 'OFFICE-SRV', 'sub': 'This server', 'ip': '192.168.1.10', 'type': 'server', 'si': 'server', 'online': true},
          <String, dynamic>{'id': 'b07b25904ce1', 'name': 'ACCOUNTS-01', 'ip': '192.168.1.21', 'type': 'pc', 'si': '', 'online': true, 'isNew': false},
          <String, dynamic>{'id': '9a2f11c85d03', 'name': 'Unknown device', 'type': 'unknown', 'isNew': true},
        ],
      });
      expect(n.devices.length, 3);
      expect(n.scannedAt, isNotNull);
      expect(n.devices[0].isServer, isTrue);
      expect(n.devices[0].isComputer, isFalse);
      expect(n.devices[1].isComputer, isTrue);
      expect(n.devices[1].typeText, 'PC');
      expect(n.devices[2].isNew, isTrue);
      expect(n.devices[2].online, isFalse);
      expect(pcKey('ACCOUNTS-01.solutioninfo.local'), 'accounts-01');
      expect(pcKey('SOLUTIONINFO\\Reception'), 'reception');
      expect(pcKey('A-VERY-LONG-PC-NAME-HERE'), 'a-very-long-pc-');
    });

    test('a person is read with defaults filled in, and fields the app does not edit go back unchanged', () {
      final s = AccountsState.fromJson(<String, dynamic>{
        'domain': <String, dynamic>{'joined': true, 'name': 'SOLUTIONINFO'},
        'workspace': <String, dynamic>{
          'company': 'Solution Infotech',
          'catalog': [
            <String, dynamic>{'id': 'tally', 'name': 'Tally Prime', 'path': 'C:\\Program Files\\TallyPrime\\tally.exe', 'ini': 'Ty'},
          ],
        },
        'accounts': [
          <String, dynamic>{
            'id': 'accounts1',
            'account': 'SOLUTIONINFO\\accounts1',
            'user': 'accounts1',
            'now': true,
            'sessionId': 2,
            'lastSeen': '2026-10-24T09:13:00.123+05:30',
            'rule': <String, dynamic>{
              'user': 'accounts1',
              'blocked': false,
              'apps': <String, dynamic>{'tally.exe': 2},
              'revision': 3,
              'mode': 'workspace',
              'tiles': ['tally'],
              'folders': [
                <String, dynamic>{'name': 'Accounts', 'path': 'D:\\Tally\\Data\\Accounts', 'letter': 'z', 'access': 'ro'},
              ],
            },
          },
        ],
        'overridden': ['drives'],
      });
      expect(s.domain.name, 'SOLUTIONINFO');
      expect(s.workspace.showNotice, isTrue);
      expect(s.workspace.app('tally')?.folder, 'C:\\Program Files\\TallyPrime');
      expect(s.overrides('drives'), isTrue);
      expect(s.clipboardDirections, isTrue);
      expect(s.zone, 'India Standard Time');
      final a = s.accounts.single;
      expect(a.name, 'accounts1');
      expect(a.sessionId, 2);
      final r = a.rule;
      expect(r.workspace, isTrue);
      expect(r.style, 'centre');
      expect(r.folders.single.letter, 'Z');
      expect(r.folders.single.readOnly, isTrue);
      expect(r.hours.on, isFalse);
      expect(r.hours.days, <bool>[true, true, true, true, true, true, false]);
      expect(r.hours.from, '09:00');
      expect(r.hours.to, '19:00');
      expect(r.hours.warnMinutes, 10);
      expect(r.pcs.only, isFalse);
      expect(r.copyOut, isNull);

      final edited = r.copyWith(tiles: <String>['tally', 'excel']).withClipboard(copyOut: 1, pasteIn: null);
      expect(edited.sameAs(r), isFalse);
      expect(edited.look == r.look, isFalse);
      final out = edited.toJson();
      expect(out['blocked'], false);
      expect(out['apps'], <String, dynamic>{'tally.exe': 2});
      expect(out['revision'], 3);
      expect(out['tiles'], <String>['tally', 'excel']);
      expect(out['copyOut'], 1);
      expect(out['pasteIn'], isNull);
      expect((out['hours'] as Map<String, dynamic>)['warnMinutes'], 10);
      expect(r.sameAs(PersonRule.fromJson(r.toJson())), isTrue);
    });

    test('summaries of a rule read like the board', () {
      final h = WorkHours.fromJson(<String, dynamic>{'on': true});
      expect(hoursSummary(h), 'Mon to Sat, 9:00 am to 7:00 pm. Warned 10 minutes before, then signed out.');
      expect(hoursSummary(h.copyWith(on: false)), 'They can sign in at any time.');
      expect(pcsSummary(const PcRule(mode: 'only', list: <String>['ACCOUNTS-01'])), 'Only ACCOUNTS-01');
      expect(pcsSummary(const PcRule(mode: 'any', list: <String>[])), 'Any PC');
    });

    test('a new program gets a free catalog id', () {
      const tally = CatalogApp(raw: <String, dynamic>{}, id: 'tally', name: 'Tally', path: 'C:\\T\\tally.exe', args: '', ini: 'Ty');
      expect(catalogIdFor('Tally', <CatalogApp>[tally]), 'tally-2');
      expect(catalogIdFor('Microsoft Excel', <CatalogApp>[tally]), 'microsoft-excel');
      expect(catalogIdFor('!!!', <CatalogApp>[]), 'app');
    });

    test('the security state is read, with the e-mail switches on unless they were turned off', () {
      final s = SecurityState.fromJson(<String, dynamic>{
        'port': <String, dynamic>{'mode': 'closed', 'state': 'pending', 'rdpPort': 3389, 'pendingUntil': '2026-10-24T18:37:00+05:30'},
        'failed24h': 4812,
        'safety': <String, dynamic>{
          'testBeforeClosing': true,
          'watchdog': <String, dynamic>{'on': true, 'linkUp': false, 'downSince': '2026-10-24T18:02:00+05:30'},
          'ruleCheck': <String, dynamic>{'inEffect': true},
          'emergency': <String, dynamic>{'on': false},
        },
        'offenders': [
          <String, dynamic>{'ip': '88.214.25.124', 'tried': ['Administrator'], 'n': 4812, 'status': 'blocked'},
        ],
        'direct': [
          <String, dynamic>{'user': 'temp_user', 'pc': 'DESKTOP-8KQ2L1M', 'address': '203.0.113.58', 'sessionId': 3},
        ],
        'mail': <String, dynamic>{'m2': false},
        'mailTo': ['admin@solutioninfotech.in'],
      });
      expect(s.port.pending, isTrue);
      expect(s.port.pendingUntil, isNotNull);
      expect(s.failed24h, 4812);
      expect(s.linkUp, isFalse);
      expect(s.linkDownSince, isNotNull);
      expect(s.ruleInEffect, isTrue);
      expect(s.autoBlock, isTrue);
      expect(s.offenders.single.tried, <String>['Administrator']);
      expect(s.direct.single.sessionId, 3);
      expect(s.mail['m1'], isTrue);
      expect(s.mail['m2'], isFalse);
      expect(s.mailTo.single, 'admin@solutioninfotech.in');
      expect(SecurityState.fromJson(<String, dynamic>{}).port.open, isTrue);
    });

    test('a check with steps keeps the reason when the server gave none', () {
      final r = StepsResult.fromJson(<String, dynamic>{
        'ok': false,
        'steps': [
          <String, dynamic>{'ok': true, 'text': 'The SI Remote link is running'},
          <String, dynamic>{'ok': false, 'text': 'A test connection through the link did not work'},
        ],
      }).withError('Remote Desktop was left open.');
      expect(r.ok, isFalse);
      expect(r.steps.length, 2);
      expect(r.steps.last.ok, isFalse);
      expect(r.error, 'Remote Desktop was left open.');
    });

    test('who is signed in is read from the live data', () {
      final s = LiveSession.fromJson(<String, dynamic>{
        'user': 'temp_user',
        'sessionId': 3,
        'state': 'Active',
        'client': 'DESKTOP-8KQ2L1M',
        'idleMinutes': 12,
        'via': 'direct',
        'address': '203.0.113.58',
      });
      expect(s.direct, isTrue);
      expect(s.stateText, 'Idle');
      expect(LiveSession.fromJson(<String, dynamic>{'state': 'Disconnected'}).stateText, 'Disconnected');
    });

    test('the live data carries the network switch, the seat limit and the features; older servers give off / no limit', () {
      final old = LiveInfo.fromJson(<String, dynamic>{
        'snapshot': <String, dynamic>{
          'users': <dynamic>[
            <String, dynamic>{'user': 'asha', 'sessionId': 2, 'state': 'Active'},
            <String, dynamic>{'user': '', 'sessionId': 9},
          ],
        },
      });
      expect(old.sessions.length, 1);
      expect(old.network, isFalse);
      expect(old.seats.limited, isFalse);
      expect(old.seats.full, isFalse);
      expect(old.features, isEmpty);

      final now = LiveInfo.fromJson(<String, dynamic>{
        'network': true,
        'seats': <String, dynamic>{'max': 5, 'used': 5, 'full': true},
        'features': <String, dynamic>{'winusers': true, 'backup': false, 'odd': 'x'},
      });
      expect(now.network, isTrue);
      expect(now.sessions, isEmpty);
      expect(now.seats.max, 5);
      expect(now.seats.used, 5);
      expect(now.seats.full, isTrue);
      expect(now.seats.limited, isTrue);
      expect(now.features['winusers'], isTrue);
      expect(now.features['backup'], isFalse);
      expect(now.features.containsKey('odd'), isFalse);

      // "network" must be exactly true; a seat limit of 0 means no limit, so nothing is shown.
      expect(LiveInfo.fromJson(<String, dynamic>{'network': 'yes'}).network, isFalse);
      expect(LiveInfo.fromJson(<String, dynamic>{'seats': <String, dynamic>{'max': 0, 'used': 3}}).seats.limited, isFalse);
    });

    test('the relay says plainly when a server is too old or does not answer', () {
      expect(Api.relayError(const ApiException(409, 'This server runs SI Remote 1.5.')), isA<NeedsUpdateException>());
      expect(Api.relayError(const ApiException(409, 'This server runs SI Remote 1.5. Update it to 1.6 to use this.')).message, kNeedsUpdate);
      expect(Api.relayError(const ApiException(409, 'This server has no usage monitor installed.')).message, kNeedsUpdate);
      // The monitor's own 409 sentences are passed on as they are.
      expect(Api.relayError(const ApiException(409, 'Asha is no longer signed in on that session. Refresh the page.')).message,
          'Asha is no longer signed in on that session. Refresh the page.');
      expect(Api.relayError(const ApiException(504, 'x')).message, kNoAnswer);
      expect(Api.relayError(const ApiException(502, 'x')).message, kNoAnswer);
      expect(Api.relayError(const ApiException(400, 'That folder does not exist.')).message, 'That folder does not exist.');
    });
  });

  testWidgets('Meter shows its label and value', (WidgetTester tester) async {
    await tester.pumpWidget(
      MaterialApp(
        theme: buildTheme(Brightness.light),
        home: const Scaffold(body: Row(children: [Meter(label: 'CPU', value: 42.4)])),
      ),
    );
    expect(find.text('CPU 42%'), findsOneWidget);
  });

  testWidgets('a two-way choice reports the other choice when it is tapped', (WidgetTester tester) async {
    String? picked;
    await tester.pumpWidget(
      MaterialApp(
        theme: buildTheme(Brightness.light),
        home: Scaffold(
          body: Column(
            children: [
              const Pill('SI Remote', tone: Tone.green),
              SegmentedChoice<String>(
                choices: const <Choice<String>>[Choice<String>('full', 'Full desktop'), Choice<String>('workspace', 'SI Remote workspace')],
                value: 'full',
                onChanged: (String v) => picked = v,
              ),
            ],
          ),
        ),
      ),
    );
    expect(find.text('SI Remote'), findsOneWidget);
    await tester.tap(find.text('SI Remote workspace'));
    expect(picked, 'workspace');
  });
}
