import { useEffect, useState } from "react";
import { api } from "../api";
import { Action, language, t } from "../ui";
import { CommitHistory, matchingCommits, type CommitPage } from "./commitHistory";

export function CommitPicker({ project, onReview, onStart }: {
  project: string; onReview: (sha: string) => Promise<void>; onStart: (sha: string) => Promise<void>;
}) {
  const [query, setQuery] = useState("");
  const [selected, setSelected] = useState("");
  const [pendingLoads, setPendingLoads] = useState(0);
  const loading = pendingLoads > 0;
  const [error, setError] = useState("");
  const [, refresh] = useState(0);
  const [session, setSession] = useState<{ history: CommitHistory; signal: AbortSignal } | null>(null);
  useEffect(() => {
    const controller = new AbortController();
    setSession({ signal: controller.signal, history: new CommitHistory((offset, head) =>
      api<CommitPage>(`/projects/${project}/commits?offset=${offset}&head=${encodeURIComponent(head)}`, undefined, controller.signal)) });
    return () => controller.abort();
  }, [project]);

  async function load(count: number) {
    if (!session) return;
    setPendingLoads(n => n + 1); setError("");
    try { await session.history.loadTo(count, () => { if (!session.signal.aborted) refresh(n => n + 1); }); }
    catch (e) { if (!session.signal.aborted) setError(e instanceof Error ? e.message : String(e)); }
    finally { if (!session.signal.aborted) setPendingLoads(n => n - 1); }
  }
  useEffect(() => {
    if (!query.trim() || !session) return;
    const timer = setTimeout(() => { void load(500); }, 250);
    return () => clearTimeout(timer);
    // The session owns the cache; a new query searches the same pinned history.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [query, session]);
  const commits = session?.history.commits ?? [];
  const matches = matchingCommits(commits, query);
  const sha = selected || (/^[a-f\d]{4,40}$/i.test(query.trim()) ? query.trim() : "");
  return <>
    <div className="buttons">
      <input className="commit-search" type="search" aria-label={t("Поиск коммита", "Find commit")}
        placeholder={t("Часть SHA или названия коммита", "Part of SHA or commit title")}
        value={query} onChange={e => { setQuery(e.target.value); setSelected(""); }} />
      <Action disabled={!sha} onClick={() => onReview(sha)}>{t("Проверить коммит", "Review commit")} {sha.slice(0, 8)}</Action>
      {sha ? <a className="download-button" href={`/api/v1/projects/${encodeURIComponent(project)}/commits/${encodeURIComponent(sha)}/diff`} download>{t("Скачать diff", "Download diff")}</a>
        : <button disabled title={t("Выберите коммит или введите SHA", "Select a commit or enter a SHA")}>{t("Скачать diff", "Download diff")}</button>}
      <button disabled={loading || !session?.history.hasMore} onClick={() => void load(error && query.trim() ? Math.max(500, commits.length + 100) : commits.length + 100)}>
        {loading ? t("Загрузка…", "Loading…") : error ? t("Повторить загрузку", "Retry loading") : session?.history.hasMore ? t("Загрузить ещё 100", "Load 100 more") : t("Конец истории", "End of history")}
      </button>
      <Action disabled={!sha} onClick={() => onStart(sha)}>{t("Начать мониторинг с этого SHA", "Set monitoring start SHA")}</Action>
    </div>
    <p className="muted" role="status">{query.trim() || commits.length ?
      `${t("Найдено", "Matching")}: ${matches.length} · ${t("Загружено", "Loaded")}: ${commits.length}${loading ? t(" · Поиск продолжается…", " · Searching…") : ""}` :
      t("Начните вводить SHA, часть названия или описания — поиск загрузит последние 500 коммитов.", "Type a SHA, part of the title or description to search the latest 500 commits.")}</p>
    {error && <p className="error" role="alert">{error}</p>}
    {!!matches.length && <div className="commit-list" role="radiogroup" aria-label={t("Коммиты", "Commits")}>
      {matches.map(c => {
        const author = c.author || t("Автор неизвестен", "Unknown author");
        const date = c.date ? new Date(c.date).toLocaleString(language === "ru" ? "ru-RU" : "en-GB") : "";
        return <label className="commit-row" key={c.sha} title={`${c.sha}\n${author} · ${date}\n\n${c.message || c.subject}`}>
          <input type="radio" name={`commit-${project}`} value={c.sha} checked={selected === c.sha} onChange={() => setSelected(c.sha)} />
          <code>{c.sha.slice(0, 10)}</code><span className="commit-author">{author}</span>
          <time dateTime={c.date ?? undefined}>{date}</time><span className="commit-description">{c.subject}</span>
        </label>;
      })}
    </div>}
  </>;
}
