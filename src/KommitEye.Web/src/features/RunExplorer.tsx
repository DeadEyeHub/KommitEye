import { Fragment, useEffect, useState } from "react";
import { api } from "../api";
import { duration, language, t } from "../ui";
import { statusLabel } from "./RunHistory";
import { stageNames } from "./GenerationSettings";
import "./run-explorer.css";

type Run = {
  id: number; subject?: string; sha: string; branch: string; repository: string; projectId: string;
  model: string; startedAt: string; status: string; error?: string; durationMs: number;
  detailsRetained: boolean; legacy: boolean; findings: number;
};
type Tool = { tool: string; calls: number; errors: number; retries: number; durationMs: number };
type Stats = { run: Run; tools: Tool[]; tokens: number; input: number; output: number; requests: number; missingUsage: number };
type CallRow = { number: number; callId: string; tool: string; startedAt: string; durationMs: number; status: string; retryOf?: string };
type Call = CallRow & { arguments: string; result?: string; error?: string; providerCallId?: string };
type ResponseTimes = { durationMs: number | null; estimatedReadMs: number | null };
type ResponseRow = ResponseTimes & { id: number; time: string; finish: string };
type Generation = { stage: string; effort: string; firstAnswerMs: number | null;
  reasoningTokens: number | null; effortRetries: number; reason: string | null };
type ResponseDetail = ResponseTimes & { generation?: Generation; id: number; body: string; time: string; toolCount: number; firstDataMs: number | null; usage: {
  total: number; input: number; output: number; hasInput: boolean; hasOutput: boolean;
} | null };

function useResource<T>(path: string, revision = 0): { data?: T; error?: string } {
  const [state, set] = useState<{ path: string; data?: T; error?: string }>({ path: "" });
  useEffect(() => {
    const controller = new AbortController();
    api<T>(path, undefined, controller.signal).then(data => {
      if (!controller.signal.aborted) set({ path, data });
    }).catch(e => { if (!controller.signal.aborted) set({ path, error: e.message }); });
    return () => controller.abort();
  }, [path, revision]);
  return state.path === path ? state : {};
}
function Loading({ error }: { error?: string }) {
  return error ? <p className="error" role="alert">{error}</p> : <p role="status">{t("Загрузка…", "Loading…")}</p>;
}
const number = (v: number) => v.toLocaleString(language);
const time = (v: string) => new Date(v).toLocaleTimeString(language);
const date = (v: string) => new Date(v).toLocaleString(language, { day: "2-digit", month: "short", hour: "2-digit", minute: "2-digit", year: "numeric" });
function Timing({ status, ms }: {status: string; ms: number}) {
  return <>{status === "running" || (status === "interrupted" && !ms) ? "—" : duration(ms)}</>;
}
type Page<T> = { items: T[]; page: number; totalPages: number };
function traceUrl(changes: Record<string, string | number | null>) {
  const url = new URL(location.href);
  if (!url.searchParams.has("trace")) url.searchParams.set("trace", "0");
  url.searchParams.delete("diagnostic");
  for (const [key, value] of Object.entries(changes)) {
    if (value == null || value === "") url.searchParams.delete(key);
    else url.searchParams.set(key, String(value));
  }
  return url.pathname + url.search + url.hash;
}
function navigate(url: string) {
  window.history.pushState(null, "", url);
  window.dispatchEvent(new PopStateEvent("popstate"));
}
function pageNumber(value: string | null) {
  const n = Number(value);
  return Number.isInteger(n) && n > 0 && n <= 2147483647 ? n : 1;
}
function Pager({ page, totalPages, param }: { page: number; totalPages: number; param: string }) {
  if (totalPages < 2) return null;
  const link = (n: number, label: string | number) => <a key={label} href={traceUrl({ [param]: n })}
    aria-current={label === page ? "page" : undefined}
    aria-label={typeof label === "number" ? `${t("Страница", "Page")} ${n}` : label} onClick={e => {
      if (e.button || e.ctrlKey || e.metaKey || e.shiftKey || e.altKey) return;
      e.preventDefault();
      if (n !== page) navigate(e.currentTarget.href);
    }}>{label}</a>;
  return <nav className="trace-pager" aria-label={t("Страницы", "Pages")}>
    {page > 1 && link(page - 1, t("Назад", "Previous"))}
    {Array.from({ length: totalPages }, (_, i) => link(i + 1, i + 1))}
    {page < totalPages && link(page + 1, t("Далее", "Next"))}
  </nav>;
}

export function RunExplorer() {
  const [locationSearch, setLocationSearch] = useState(location.search);
  useEffect(() => { const pop = () => setLocationSearch(location.search); window.addEventListener("popstate", pop); return () => window.removeEventListener("popstate", pop); }, []);
  const route = new URLSearchParams(locationSearch);
  const id = Number(route.get("trace"));
  if (id > 0) return <RunDetail key={id} id={id} route={route} close={() => navigate(traceUrl({trace: 0, eventPage: null, traceView: null, traceTool: null}))}/>;
  return <RunList key={route.get("runSearch") || ""} route={route}/>;
}
function RunList({ route }: { route: URLSearchParams }) {
  const search = route.get("runSearch") || "", status = route.get("runStatus") || "";
  const [query, setQuery] = useState(search), [revision, refresh] = useState(0);
  const params = new URLSearchParams({ search, page: String(pageNumber(route.get("runPage"))) });
  if (status) params.set("status", status);
  const list = useResource<Page<Run>>(`/diagnostics/runs?${params}`, revision);
  return <>
    <form className="report-controls" onSubmit={e => { e.preventDefault(); navigate(traceUrl({runPage: null, runSearch: query.trim()})); refresh(v => v + 1); }}>
      <label className="report-search">{t("Найти прогон", "Find a run")}<input type="search" value={query} onChange={e => setQuery(e.target.value)}
        placeholder={t("SHA, заголовок, ветка или номер прогона", "SHA, subject, branch or run number")} /></label>
      <label>{t("Статус", "Status")}<select value={status} onChange={e => navigate(traceUrl({runStatus: e.target.value, runPage: null}))}>
        <option value="">{t("Все статусы", "All statuses")}</option>
        {["running", "completed", "failed", "canceled", "paused", "interrupted", "skipped", "imported"].map(s => <option key={s} value={s}>{statusLabel(s)}</option>)}
      </select></label>
      <button type="submit">{t("Показать", "Show runs")}</button>
    </form>
    {!list.data ? <Loading error={list.error} /> : list.data.items.length === 0 ? <p>{t("Прогонов по этому запросу нет.", "No matching runs.")}</p> :
      <div className="trace-runs">{list.data.items.map(run => <article key={run.id}>
        <div><button className="review-title-button" onClick={() => navigate(traceUrl({ trace: run.id, traceView: null, traceTool: null, eventPage: null }))}>{run.subject || run.sha.slice(0,12)}</button>
          <small><code>{run.sha.slice(0,8)}</code> · {run.repository} · {run.branch.replace("refs/heads/", "")}</small></div>
        <div><b className={"trace-status "+run.status}>{statusLabel(run.status)}</b><small>{date(run.startedAt)} · #{run.id}</small></div>
        <div><Timing ms={run.durationMs} status={run.status} /><small>{run.model || "—"}</small></div>
        {run.detailsRetained && <a className="download-button" href={`/api/v1/review-runs/${run.id}/log?download=true`} download>
          {t("Скачать полный лог коммита", "Download full commit log")}
        </a>}
      </article>)}</div>}
    {list.data && <Pager page={list.data.page} totalPages={list.data.totalPages} param="runPage"/>}
  </>;
}

function RunDetail({ id, route, close }: { id: number; route: URLSearchParams; close: () => void }) {
  const [revision, refresh] = useState(0);
  const view = route.get("traceView") === "responses" ? "responses" : "calls";
  const filter = view === "calls" ? route.get("traceTool") || "" : "";
  const page = pageNumber(route.get("eventPage"));
  const setView = (value: string) => navigate(traceUrl({traceView: value, eventPage: null}));
  const { data, error } = useResource<Stats>(`/diagnostics/runs/${id}`, revision);
  const run = data?.run;
  return <>
    <div className="trace-toolbar"><button className="text-button" onClick={close}>{t("Все прогоны", "All runs")}</button>
      <button onClick={() => refresh(n => n + 1)}>{t("Обновить", "Refresh")}</button></div>
    {!data || !run ? <Loading error={error} /> : <>
      <div className="trace-heading"><div><h2>{run.subject || run.sha.slice(0,12)}</h2>
        <small><code>{run.sha}</code> · #{id}</small></div><b className={"trace-status "+run.status}>{statusLabel(run.status)}</b></div>
      <p className="trace-meta">{run.repository} · {run.branch} · {run.model || t("Модель неизвестна", "Unknown model")} · {date(run.startedAt)}</p>
      {run.error && <p className="error">{run.error}</p>}
      <dl className="trace-metrics">
        <div><dt>{t("Время ревью", "Review duration")}</dt><dd><Timing status={run.status} ms={run.durationMs} /></dd></div>
        <div><dt>{t("Вызовы инструментов", "Tool calls")}</dt><dd>{run.legacy ? "—" : number(data.tools.reduce((sum,v) => sum + v.calls, 0))}</dd></div>
        <div><dt>{t("Запросы модели", "Model requests")}</dt><dd>{run.legacy ? "—" : number(data.requests)}</dd></div>
        <div><dt>{t("Токены", "Tokens")}</dt><dd>{data.requests && (data.tokens || !data.missingUsage) ? number(data.tokens) : "—"}</dd>
          {data.requests > 0 && <small>{t("вход / выход", "in / out")} · {number(data.input)} / {number(data.output)}</small>}</div>
      </dl>
      {data.missingUsage > 0 && <p className="muted">{t("Провайдер прислал неполные данные о токенах. Таких запросов", "Requests with incomplete provider token counts")}: {number(data.missingUsage)}.</p>}
      {data.tools.length > 0 && <details className="trace-tools"><summary>{t("Статистика по инструментам", "Statistics by tool")} ({data.tools.length})</summary>
        <div className="performance-table"><table><thead><tr>{[t("Инструмент","Tool"),t("Вызовы","Calls"),t("Ошибки","Errors"),t("Повторы","Retries"),t("Всего времени","Total time")].map(s => <th key={s}>{s}</th>)}</tr></thead>
          <tbody>{data.tools.map(v => <tr key={v.tool}><th>{v.tool}</th><td>{number(v.calls)}</td><td>{v.errors}</td><td>{v.retries}</td><td>{duration(v.durationMs)}</td></tr>)}</tbody></table></div></details>}
      {!run.detailsRetained ? <p className="empty">{run.legacy ? t("Для импортированного отчёта подробный журнал отсутствует.", "Imported reports have no detailed trace.") :
        t("Подробный журнал удалён. Сводные показатели сохранены.", "The detailed trace has expired or was cleared. Summary statistics are retained.")}</p> : <>
        <div className="trace-toolbar"><div className="trace-tabs"><button aria-pressed={view === "calls"} onClick={() => setView("calls")}>{t("Вызовы по времени", "Call timeline")}</button>
          <button aria-pressed={view === "responses"} onClick={() => setView("responses")}>{t("Ответы модели", "Model responses")}</button></div>
          <a href={`/api/v1/review-runs/${id}/log?download=true`} download>{t("Скачать лог прогона", "Download run log")}</a></div>
        {view === "calls" && <label className="trace-filter">{t("Инструмент", "Tool")} <select value={filter} onChange={e => navigate(traceUrl({traceTool: e.target.value, eventPage: null}))}>
          <option value="">{t("Все инструменты", "All tools")}</option>{data.tools.map(v => <option key={v.tool}>{v.tool}</option>)}</select></label>}
        <Timeline key={`${view}/${filter}/${page}`} id={id} view={view} filter={filter} page={page} revision={revision}/>
      </>}
    </>}
  </>;
}

function Timeline({id, view, filter, page, revision}: {id:number; view:"calls"|"responses"; filter:string; page:number; revision:number}) {
  const [expanded, setExpanded] = useState("");
  const path = `/diagnostics/runs/${id}/${view}?page=${page}${filter ? "&tool="+encodeURIComponent(filter) : ""}`;
  const {data, error} = useResource<Page<CallRow | ResponseRow>>(path, revision);
  if (!data) return <Loading error={error}/>;
  if (!data.items.length) return <p>{t("Записей пока нет.", "No entries recorded.")}</p>;
  return <><ol className="trace-list">{data.items.map(row => {
    const call = "callId" in row ? row : null;
    const response = "finish" in row ? row : null;
    const key = call?.callId || String(response!.id);
    const open = expanded === key;
    return <li key={key}><button className="trace-row" aria-expanded={open} onClick={() => setExpanded(open ? "" : key)}>
      <time title={call ? t("Начало вызова", "Call started") : t("Ответ записан", "Response logged")}>{time(call?.startedAt || response!.time)}</time>
      <span><b>{call?.tool || response!.finish}</b><small>{call?.callId || `#${key}`}{call?.retryOf && ` · ${t("повтор", "retry")} ${call.retryOf}`}</small></span>
      {call && <><span className={"trace-status "+call.status}>{statusLabel(call.status)}</span><strong><Timing status={call.status} ms={call.durationMs}/></strong></>}
      {response && <strong className="response-duration"><ResponseDuration timing={response}/></strong>}
      <span aria-hidden="true" className="trace-arrow" /></button>
      {open && <div className="trace-inspect">{call ? <CallInspection id={call.callId} revision={revision}/> :
        <ResponseInspection run={id} id={response!.id} revision={revision}/>}</div>}</li>;
  })}</ol>
    <Pager page={data.page} totalPages={data.totalPages} param="eventPage"/></>;
}

function ResponseDuration({timing}: {timing: ResponseTimes}) {
  if (timing.durationMs != null) return <>{t("Время ответа", "Response time")} · {duration(timing.durationMs)}</>;
  if (timing.estimatedReadMs != null) return <span title={t("От начала чтения до записи ответа в старом логе", "From the start of reading to the logged response in this older trace")}>
    {t("Чтение ответа", "Response read time")} ≈ {duration(timing.estimatedReadMs)}</span>;
  return <>{t("Время ответа неизвестно", "Response time unavailable")}</>;
}

function ResponseInspection({run, id, revision}: {run:number; id:number; revision:number}) {
  const {data,error} = useResource<ResponseDetail>(`/diagnostics/runs/${run}/responses/${id}`,revision);
  return data ? <Message response={data}/> : <Loading error={error}/>;
}
function GenerationDetails({data}: {data: Generation}) {
  const stage = data.stage.charAt(0).toLowerCase() + data.stage.slice(1);
  const reasons: Record<string, string> = {
    thinking_characters: t("Лимит символов размышлений", "Reasoning character limit"),
    thinking_seconds: t("Лимит времени размышлений", "Reasoning time limit"),
    token_limit: t("Лимит токенов", "Token limit"),
    thinking_conflict: t("Конфликт настроек размышлений", "Conflicting thinking settings"),
  };
  return <p>{stageNames()[stage]} · {t("Запрошенная глубина", "Requested effort")} {data.effort}
    {data.firstAnswerMs != null && <> · {t("До текста или вызова", "First text or call")} {duration(data.firstAnswerMs)}</>}
    {data.reasoningTokens != null && <> · {t("Токены размышлений", "Reasoning tokens")} {number(data.reasoningTokens)}</>}
    {" · "}{t("Повторов со снижением глубины", "Lower-effort retries")} {data.effortRetries}
    {data.reason && <> · {reasons[data.reason] ?? data.reason}</>}
  </p>;
}
function Message({response}: {response:ResponseDetail}) {
  const usage = response.usage;
  const sections = response.body.replace(/\r\n/g, "\n").split(/\n\n(content|reasoning_content|reasoning|tool_calls):\n/);
  const titles: Record<string,string> = {content:t("Текст ответа","Response text"),reasoning:t("Пояснение модели","Model reasoning"),
    reasoning_content:t("Пояснение модели","Model reasoning"),tool_calls:t("Запрошенные вызовы","Requested calls")};
  return <div className="trace-message"><h4>{t("Ответ модели", "Model response")}</h4>
    <p><ResponseDuration timing={response}/>
      {response.firstDataMs != null && <> · {t("до первых данных", "until first data")}: {duration(response.firstDataMs)}</>}</p>
    {response.generation && <GenerationDetails data={response.generation}/>}
    <p>{t("Токены запроса", "Request tokens")}: {usage ? `${number(usage.total)} · ${t("вход", "in")} ${usage.hasInput ? number(usage.input) : "—"} / ${t("выход", "out")} ${usage.hasOutput ? number(usage.output) : "—"}` : t("нет данных", "unavailable")}
      {response.toolCount > 1 && <> · {t("вызовов в этом ответе", "calls in this response")}: {response.toolCount}</>}</p>
    {sections.slice(1).map((part,i) => i % 2 === 0 ? <Fragment key={i}><h5>{titles[part]}</h5><pre>{sections[i+2]?.trim()}</pre></Fragment> : null)}
    <details><summary>{t("Исходная запись", "Raw log entry")}</summary><pre>{response.body}</pre></details>
  </div>;
}
function formatPayload(raw: string) {
  try {return JSON.stringify(JSON.parse(raw), null, 2);} catch {return raw;}
}
function CallInspection({id, revision}: {id:string; revision:number}) {
  const {data,error} = useResource<{call:Call; response:ResponseDetail|null}>(`/diagnostics/calls/${encodeURIComponent(id)}`,revision);
  if (!data) return <Loading error={error}/>;
  return <>{data.response ? <Message response={data.response}/> : <p className="muted">{data.call.providerCallId ?
    t("Связанный ответ модели отсутствует в журнале.", "The linked model response is unavailable.") :
    t("Внутренний вызов сервера. Отдельного запроса модели нет.", "Server-initiated call. No model request was recorded for it.")}</p>}
    <details open><summary>{t("Аргументы", "Arguments")}</summary><pre>{formatPayload(data.call.arguments)}</pre></details>
    <details><summary>{t("Результат инструмента", "Tool result")}</summary><pre>{data.call.result == null ? t("Ответ не получен", "No result received") : formatPayload(data.call.result)}</pre></details>
    {data.call.error && <pre className="error">{data.call.error}</pre>}</>;
}
