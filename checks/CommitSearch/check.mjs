import assert from "node:assert/strict";
import { CommitHistory, matchingCommits } from "../../src/KommitEye.Web/src/features/commitHistory.ts";

const commits = Array.from({ length: 650 }, (_, i) => ({
  sha: (i + 1).toString(16).padStart(40, "0"), subject: `Изменение ${i + 1} — title`,
  message: `Изменение ${i + 1}\n\nDescription body ${i + 1}`, author: "Fixture", date: null,
}));
const requests = [];
const history = new CommitHistory(async (offset, head) => {
  requests.push({ offset, head });
  await new Promise(resolve => setTimeout(resolve, 1));
  return { head: "pinned-head", commits: commits.slice(offset, offset + 100), hasMore: offset + 100 < commits.length };
});
await Promise.all([history.loadTo(100), history.loadTo(500), history.loadTo(500)]);
assert.equal(history.commits.length, 500);
assert.deepEqual(requests.map(r => r.offset), [0, 100, 200, 300, 400]);
assert.equal(requests[0].head, "");
assert.ok(requests.slice(1).every(r => r.head === "pinned-head"));
assert.deepEqual(matchingCommits(history.commits, "  НЕНИЕ 432 ").map(c => c.sha), [commits[431].sha]);
assert.deepEqual(matchingCommits(history.commits, "BODY 432"), [commits[431]]);
assert.deepEqual(matchingCommits(history.commits, "000001b0"), [commits[431]]);
assert.equal(matchingCommits(history.commits, "not present").length, 0);
assert.equal(matchingCommits(history.commits, "").length, 500);
await history.loadTo(500);
assert.equal(requests.length, 5, "typing again uses cached commits");
await history.loadTo(700);
assert.equal(history.commits.length, 650);
assert.equal(history.hasMore, false);
await history.loadTo(800);
assert.equal(requests.length, 7);

let attempts = 0;
const retry = new CommitHistory(async () => {
  if (++attempts === 1) throw new Error("Temporary failure");
  return { head: "head", commits: commits.slice(0, 2), hasMore: false };
});
await assert.rejects(retry.loadTo(500), /Temporary failure/);
await retry.loadTo(500);
assert.equal(retry.commits.length, 2);
const empty = new CommitHistory(async () => ({ head: "head", commits: [], hasMore: true }));
await empty.loadTo(500);
assert.equal(empty.hasMore, false, "empty pages cannot cause an endless load");
console.log("PASS: automatic 500-commit cache, concurrent paging, partial SHA/title/body search, older history and retry.");
