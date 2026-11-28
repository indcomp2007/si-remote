// Runs the browser tests of the admin page against a stand-in for the cloud service and the monitors.
//   NODE_PATH=/opt/npm-tools/node_modules node web/test/portal.spec.mjs [filter]
//   SPEC_GROUPS=users,security  runs only those groups
//   SHOT=/some/dir  saves a picture of every page that failed
import { run } from "./harness.mjs";
const groups = (process.env.SPEC_GROUPS || "core,dashboard,users,security,admin,v19,v20,v21,v22,v23,v24,v24b,v242,v25,v26-rapp,v26-admin,v26-share,v26-device,v27,v28,v29,link-col,local-abilities").split(",");
for (const g of groups) await import("./spec-" + g + ".mjs").catch((e) => { if (e.code === "ERR_MODULE_NOT_FOUND" && String(e.message).includes("spec-" + g)) console.log("(no spec-" + g + " yet)"); else throw e; });
const ok = await run(process.argv[2]);
process.exit(ok ? 0 : 1);
