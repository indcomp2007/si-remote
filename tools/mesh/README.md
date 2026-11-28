# SI Remote help server (MeshCentral)
1. A Windows VPS (1 vCPU, 1 GB is enough), Node.js LTS installed.
2. DNS: `help.shavi.in` A-record to the VPS, grey cloud (not proxied).
3. Run `install-mesh-server.ps1 -HostName help.shavi.in -Email admin@solutioninfotech.in` as Administrator.
4. Open https://help.shavi.in, create the first account (administrator). In My Account → turn on 2FA.
5. Worker variables: MESH_URL, MESH_KEY (printed by the script), MESH_USER, MESH_PASS. The Worker makes the device groups itself.
