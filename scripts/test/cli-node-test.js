"use strict";

const assert = require("node:assert/strict");
const { execFileSync } = require("node:child_process");
const fs = require("node:fs");
const os = require("node:os");
const path = require("node:path");
const { test } = require("node:test");
const cli = path.resolve(__dirname, "../cli/agentbar");
const windows = process.platform === "win32";

function fixture(t) {
  const home = fs.mkdtempSync(path.join(os.tmpdir(), "agentbar-cli-node-"));
  t.after(() => fs.rmSync(home, { recursive: true, force: true }));
  // Use only sandbox paths for both AgentBar state and the agent configs it reads.
  const env = {
    HOME: home,
    USERPROFILE: home,
    SystemRoot: process.env.SystemRoot,
    ProgramFiles: path.join(home, "Program Files"),
    NVM_SYMLINK: path.join(home, "nvm", "current"),
    LOCALAPPDATA: path.join(home, "AppData", "Local"),
  };
  fs.mkdirSync(path.join(home, ".claude"));
  const run = (...args) => execFileSync(process.execPath, [cli, ...args], { encoding: "utf8", env, timeout: 10000 });
  const doctor = () => Object.fromEntries(JSON.parse(run("doctor", "--json")).map(row => [row.id, row]));
  return { home, env, run, doctor };
}

const windowsInstallations = {
  "official installer": env => path.join(env.ProgramFiles, "nodejs"),
  "nvm-windows": env => env.NVM_SYMLINK,
  "Volta": env => path.join(env.LOCALAPPDATA, "Volta", "bin"),
  "Scoop": env => path.join(env.USERPROFILE, "scoop", "shims"),
};

for (const [name, installPath] of Object.entries(windowsInstallations)) {
  test("doctor recognizes the " + name + " path to the running node", { skip: !windows }, t => {
    const { env, doctor } = fixture(t);
    const dir = installPath(env);
    fs.mkdirSync(path.dirname(dir), { recursive: true });
    fs.symlinkSync(path.dirname(fs.realpathSync(process.execPath)), dir, "junction");
    const rows = doctor();
    assert.equal(rows["node.stable"].status, "ok");
    assert.equal(rows["node.found"].detail, path.join(dir, "node.exe"));
  });
}

test("doctor gives Windows guidance when the candidate points at a different node", { skip: !windows }, t => {
  const { env, doctor } = fixture(t);
  const dir = windowsInstallations["official installer"](env);
  fs.mkdirSync(dir, { recursive: true });
  fs.writeFileSync(path.join(dir, "node.exe"), "");
  const rows = doctor();
  assert.equal(rows["node.stable"].status, "warn");
  assert.match(rows["node.stable"].fix, /Windows/);
  assert.doesNotMatch(rows["node.stable"].fix, /\/usr\/local\/bin/);
  assert.equal(rows["node.found"].detail, process.execPath);
});

test("statusline writes the stable Windows alias", { skip: !windows }, t => {
  const { home, env, run } = fixture(t);
  const dir = windowsInstallations["nvm-windows"](env);
  fs.mkdirSync(path.dirname(dir), { recursive: true });
  fs.symlinkSync(path.dirname(fs.realpathSync(process.execPath)), dir, "junction");
  run("statusline", "--install");
  const config = JSON.parse(fs.readFileSync(path.join(home, ".claude", "settings.json"), "utf8"));
  assert.ok(config.statusLine.command.startsWith('"' + path.join(dir, "node.exe") + '" '));
});

test("doctor still recognizes a Unix alias", { skip: windows }, t => {
  const { home, doctor } = fixture(t);
  const dir = path.join(home, ".local", "bin");
  fs.mkdirSync(dir, { recursive: true });
  fs.symlinkSync(process.execPath, path.join(dir, "node"));
  const rows = doctor();
  assert.equal(rows["node.stable"].status, "ok");
  assert.equal(fs.realpathSync(rows["node.found"].detail), fs.realpathSync(process.execPath));
});
