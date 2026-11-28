
## Fix (19 Nov 2026): remote help never reached the PC
- The request expired 2 minutes after the admin asked, but an idle PC checks in only every 5 minutes, so the question usually died before the PC heard of it (admin saw "Nobody answered on the PC"; nothing appeared on the PC).
- Now the person's 2 minutes start when the PC has actually received the question (new column `assist.delivered_at`, added automatically); a PC that has not checked in gets 10 minutes to pick it up, after which the reason says the PC did not check in.
- Worker only: paste the rebuilt `worker-4.4.js` (copied to `INSTALL-THIS-4.4`). Tests: 1281 passed, the same 30 old version-string failures as before the change.
