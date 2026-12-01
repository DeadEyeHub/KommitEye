// Development-only browser fixture. Open /checks/logs.html with the Vite server.
import React from "react";
import { createRoot } from "react-dom/client";
import { flushSync } from "react-dom";
import { LogView } from "../src/features/LogView";
import { CommitPicker } from "../src/features/CommitPicker";
import { Diagnostics } from "../src/features/Diagnostics";
import "../src/style.css";

const commits = Array.from({ length: 650 }, (_, i) => ({ sha: (i + 1).toString(16).padStart(40, "0"),
  subject: `Fixture commit ${i + 1}`, message: `Fixture commit ${i + 1}\nFull message`, author: "Fixture", date: null }));
window.fetch = async input => {
  const url = new URL(String(input), location.origin);
  const offset = Number(url.searchParams.get("offset") || 0);
  return Response.json(url.pathname === "/api/v1/diagnostics" ? { items: [], hasMore: false } :
    { head: "fixture-head", commits: commits.slice(offset, offset + 100), hasMore: offset + 100 < commits.length });
};
const root = createRoot(document.getElementById("root")!);
let lines = Array.from({ length: 100 }, (_, i) => `Event ${i + 1} | fixture journal entry`).join("\n");
let generation = 0;
let status = "Checking…";
function render() {
  flushSync(() => root.render(<main style={{ padding: 24, maxWidth: 1400, margin: "auto" }}>
    <h1>4.2.2 UI fixture</h1><p role="status">{status}</p>
    <section className="panel"><h2>Selected project</h2>
      <CommitPicker project="fixture" onReview={async () => {}} onStart={async () => {}} />
      <h2>Journal</h2><LogView key={generation} text={lines} />
    </section><Diagnostics />
  </main>));
}
const nextPaint = () => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
const log = () => document.querySelector<HTMLPreElement>("pre.log")!;
const atEnd = () => log().scrollTop + log().clientHeight >= log().scrollHeight - 2;
const check = (condition: boolean, message: string) => { if (!condition) throw new Error(message); };
async function run() {
  render(); await nextPaint();
  check(atEnd(), "Initial log must open at the bottom");
  lines += "\nEvent 101 | new event"; render(); await nextPaint();
  check(atEnd(), "New events must follow the bottom");
  log().scrollTop = 0; log().dispatchEvent(new Event("scroll")); await nextPaint();
  lines += "\nEvent 102 | preserve reading position"; render(); await nextPaint();
  check(log().scrollTop === 0, "New events must preserve manual scroll position");
  generation++; render(); await nextPaint();
  check(atEnd(), "Reopening must reset to the bottom");
  lines = "No events yet"; generation++; render(); await nextPaint();
  lines = Array.from({ length: 100 }, (_, i) => `Event ${i + 1} | asynchronously loaded journal`).join("\n");
  render(); await nextPaint();
  check(atEnd(), "Asynchronously loaded text must open at the bottom");
  status = "PASS: initial open, following updates, manual scroll preservation, reopen and asynchronous load.";
  render();
}
run().catch(error => { status = "FAIL: " + error.message; render(); });
