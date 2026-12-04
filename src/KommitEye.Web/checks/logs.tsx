// Development-only browser fixture. Open /checks/logs.html with the Vite server.
import React from "react";
import { createRoot } from "react-dom/client";
import { flushSync } from "react-dom";
import { LogView } from "../src/features/LogView";
import { CommitPicker } from "../src/features/CommitPicker";
import { Diagnostics } from "../src/features/Diagnostics";
import { Projects } from "../src/features/Projects";
import "../src/style.css";

const commits = Array.from({ length: 650 }, (_, i) => ({ sha: (i + 1).toString(16).padStart(40, "0"),
  subject: `Fixture commit ${i + 1}`, message: `Fixture commit ${i + 1}\nFull message`, author: "Fixture", date: null }));
window.fetch = async input => {
  const url = new URL(String(input), location.origin);
  const page = Number(url.searchParams.get("page") || 1);
  const run = {id: 42, subject: "Fixture run", sha: "abc123", branch: "main", repository: "repo", model: "fixture",
    startedAt: "2026-01-01T10:00:00Z", status: "completed", durationMs: 4800, detailsRetained: true};
  if (url.pathname === "/api/v1/diagnostics/runs") return Response.json({items: [run], page, totalPages: 4});
  if (url.pathname === "/api/v1/diagnostics/runs/42") return Response.json({run, tools: [], requests: 1, missingUsage: 0, tokens: 10, input: 8, output: 2});
  if (url.pathname.endsWith("/42/calls")) return Response.json({items: [], page: 1, totalPages: 0});
  if (url.pathname.endsWith("/42/responses")) return Response.json({page, totalPages: 3, items: [
    {id: page * 50, time: run.startedAt, finish: "stop", durationMs: page === 3 ? null : 4800, estimatedReadMs: page === 3 ? 3500 : null}
  ]});
  if (url.pathname === "/api/v1/projects") return Response.json({ projects: [{projectId:"fixture",displayName:"Journal fixture"}], statuses:[], revision:0 });
  if (url.pathname === "/api/v1/usage") return Response.json(null);
  if (url.pathname.endsWith("/log")) return new Response("Raw journal fixture");
  if (url.pathname.endsWith("/log/human")) return Response.json([
    {id: 1, time:"2026-01-01T10:00:00Z", kind:"model", message:[
      "MODEL response | request_id=hidden | status=completed", "started: now; finish_reason: tool_calls", "",
      "reasoning_content:", "Check the changed path.", "", "content:", "I checked the file.", "", "tool_calls:",
      JSON.stringify({function:{name:"git_diff",arguments:JSON.stringify({path:"example.cs"})}})
    ].join("\r\n")},
    {id:2, time:"2026-01-01T10:00:01Z", kind:"tool", message:"git_diff", callId:"fixture_001", status:"completed", durationMs:17},
  ]);
  if (url.pathname.endsWith("/tool-calls/fixture_001")) return Response.json({arguments:"{}",result:'{"lines":[1,2]}',error:null});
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
  flushSync(() => root.render(<Projects tick={0}/>));
  await nextPaint();
  document.querySelector<HTMLButtonElement>(".text-button")!.click(); await nextPaint();
  const toggle = [...document.querySelectorAll("label")].find(el => el.textContent?.includes("Human-view"))!.querySelector("input")!;
  toggle.click(); await nextPaint();
  const human = document.querySelector(".human-journal")!;
  check(human.textContent!.includes("I checked the file.") && !human.textContent!.includes("request_id="), "Show the reply without transport headers");
  const summaries = human.querySelectorAll("summary");
  summaries[0].click(); summaries[1].click(); summaries[2].click(); await nextPaint();
  check(human.textContent!.includes("Check the changed path.") && human.textContent!.includes('\n  "path": "example.cs"') &&
    human.textContent!.includes('\n  "lines": [\n    1,'), "Show reasoning, decoded arguments and formatted tool result");
  toggle.click(); await nextPaint();
  check(log().textContent === "Raw journal fixture", "Turning off Human-view restores the raw journal");
  flushSync(() => root.render(<Diagnostics/>)); await nextPaint();
  const pageLink = (n: number) => [...document.querySelectorAll<HTMLAnchorElement>(".trace-pager a")].find(a => a.textContent === String(n))!;
  pageLink(4).click(); await nextPaint();
  check(pageLink(4).getAttribute("aria-current") === "page", "Run list jumps directly to the last page");
  document.querySelector<HTMLButtonElement>(".review-title-button")!.click(); await nextPaint();
  document.querySelectorAll<HTMLButtonElement>(".trace-toolbar .trace-tabs button")[1].click(); await nextPaint();
  check(!!document.querySelector(".response-duration")?.textContent?.match(/4[.,]8/), "Measured response time is visible before expanding");
  pageLink(3).click(); await nextPaint();
  check(pageLink(3).getAttribute("aria-current") === "page" && location.search.includes("traceView=responses") &&
    !!document.querySelector(".response-duration")?.textContent?.includes("≈"), "Response pages have direct links and label historical estimates");
  window.history.replaceState(null, "", location.pathname);
  status = "PASS: journal scrolling, Human-view, numbered page links, measured response times and legacy estimates.";
  render();
}
run().catch(error => { status = "FAIL: " + error.message; render(); });
