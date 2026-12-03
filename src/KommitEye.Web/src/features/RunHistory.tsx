import { useEffect, useRef, useState } from "react";
import { api } from "../api";
import { t } from "../ui";

type Run = { id: number; sha: string; model: string; startedAt: string; status: string; detailsRetained: boolean; legacy: boolean };
type Call = { callId: string; runId: number; tool: string; model: string; providerCallId: string | null; retryOf: string | null; status: string; durationMs: number; arguments: string; result: string | null; error: string | null };
export const statusLabel = (value: string) => ({ timeout: t("Таймаут", "Timeout"), running: t("В работе", "Running"), completed: t("Завершено", "Completed"), failed: t("Ошибка", "Failed"), canceled: t("Отменено", "Canceled"), interrupted: t("Прервано", "Interrupted"), paused: t("Пауза", "Paused"), skipped: t("Пропущено", "Skipped"), imported: t("Перенесено", "Imported") }[value] || value);

export function RunHistory({ project }: { project: string }) {
  const [runs, setRuns] = useState<Run[]>([]), [selected, setSelected] = useState<Run | null>(null);
  const [before, setBefore] = useState<number | null>(null), [refresh, setRefresh] = useState(0);
  const [text, setText] = useState(""), [callId, setCallId] = useState(""), [call, setCall] = useState<Call | null>(null);
  const [error, setError] = useState(""), [loading, setLoading] = useState(false), [follow, setFollow] = useState(true);
  const log = useRef<HTMLPreElement>(null), lookup = useRef(0);
  useEffect(() => {
    let active = true;
    setLoading(true); setError("");
    api<Run[]>(`/review-runs?project=${encodeURIComponent(project)}${before ? `&before=${before}` : ""}`)
      .then(value => { if (active) { setRuns(value); setSelected(previous => value.find(r => r.id === previous?.id) ?? value[0] ?? null); } })
      .catch(e => { if (active) setError(e.message); }).finally(() => { if (active) setLoading(false); });
    return () => { active = false; };
  }, [project, before, refresh]);
  useEffect(() => {
    let active = true;
    setText(""); setCall(null); setFollow(true); ++lookup.current;
    if (!selected?.detailsRetained) return;
    const load = () => api<string>(`/review-runs/${selected.id}/log?tail=true`).then(value => { if (active) setText(value); }).catch(e => { if (active) setError(e.message); });
    void load();
    const timer = selected.status === "running" ? setInterval(() => { void load(); }, 2000) : undefined;
    return () => { active = false; clearInterval(timer); };
  }, [selected?.id, selected?.detailsRetained, selected?.status, refresh]);
  useEffect(() => { if (follow && log.current) log.current.scrollTop = log.current.scrollHeight; }, [text, follow]);
  const findCall = async () => {
    const generation = ++lookup.current; setError(""); setCall(null);
    if (!/^\d+_\d+$/.test(callId.trim())) { setError(t("Введите ID вызова, например 42_003.", "Enter a call ID, for example 42_003.")); return; }
    try { const value = await api<Call>(`/tool-calls/${encodeURIComponent(callId.trim())}`); if (generation === lookup.current) setCall(value); }
    catch (e) { if (generation === lookup.current) setError((e as Error).message); }
  };
  return <section aria-label={t("История запусков", "Run history")}>
    <div className="report-controls">
      <label>{t("Попытка ревью", "Review attempt")}<select value={selected?.id ?? ""} onChange={e => setSelected(runs.find(r => r.id === Number(e.target.value)) ?? null)}>
        {!runs.length && <option value="">{t("Запусков пока нет", "No runs yet")}</option>}
        {runs.map(run => <option key={run.id} value={run.id}>#{run.id} · {run.sha.slice(0, 8)} · {run.model || t("Модель неизвестна", "Unknown model")} · {new Date(run.startedAt).toLocaleString()} · {statusLabel(run.status)}</option>)}
      </select></label>
      <button disabled={loading} onClick={() => { setBefore(null); setRefresh(v => v + 1); }}>{t("Последние запуски", "Latest runs")}</button>
      <button disabled={loading || runs.length < 100} onClick={() => setBefore(runs[runs.length - 1].id)}>{t("Предыдущие запуски", "Older runs")}</button>
    </div>
    <form className="buttons" onSubmit={e => { e.preventDefault(); void findCall(); }}>
      <label className="field"><span>{t("ID вызова", "Call ID")}</span><input value={callId} onChange={e => setCallId(e.target.value)} placeholder="42_003" maxLength={100} /></label>
      <button type="submit">{t("Найти вызов", "Find call")}</button>
    </form>
    {loading && <p role="status">{t("Загрузка…", "Loading…")}</p>}
    {error && <p className="error" role="alert">{error}</p>}
    {call && <section className="call-details" aria-label={t("Подробности вызова", "Call details")}>
      <h3>{call.callId} · {call.tool} · {call.model}</h3>
      <p>{statusLabel(call.status)} · {Math.round(call.durationMs)} ms {call.retryOf && <> · retry_of={call.retryOf}</>}</p>
      {call.providerCallId && <p>{t("ID провайдера", "Provider ID")}: <code>{call.providerCallId}</code></p>}
      {call.error && <p className="error">{call.error}</p>}
      <h4>{t("Аргументы", "Arguments")}</h4><pre className="log">{call.arguments}</pre>
      <h4>{t("Ответ", "Result")}</h4><pre className="log">{call.result ?? t("Ответ не получен", "No result received")}</pre>
      <a href={`/api/v1/review-runs/${call.runId}/log?download=true&call=${encodeURIComponent(call.callId)}`}>{t("Скачать лог вызова", "Download call log")}</a>
    </section>}
    {selected && <>
      <p className="muted">run={selected.id} · {statusLabel(selected.status)} · {selected.sha}</p>
      {!selected.detailsRetained ? <p>{t("Подробный лог удалён по лимиту или вручную. Отчёт и статистика сохранены.", "Detailed log expired or was cleared. The report and statistics are retained.")}</p> : <>
        <div className="buttons"><button onClick={() => { setFollow(true); if (log.current) log.current.scrollTop = log.current.scrollHeight; }}>{t("К последним", "Latest entries")}</button>
          <a href={`/api/v1/review-runs/${selected.id}/log?download=true`}>{t("Скачать полный лог", "Download full log")}</a>
          <a href={`?run=${selected.id}`}>{t("Отчёт запуска", "Run report")}</a>
        </div>
        <pre className="log" ref={log} tabIndex={0} onScroll={e => { const el = e.currentTarget; setFollow(el.scrollTop + el.clientHeight >= el.scrollHeight - 8); }}>{text || t("Записей пока нет", "No entries yet")}</pre>
      </>}
    </>}
    <p className="muted">{t("Показан последний фрагмент (до 500 записей / 128 000 символов); полный лог доступен для скачивания. Храним последние 100 завершённых попыток на проект плюс активные. Старые общие логи сохранены отдельно.", "Shows the latest tail (up to 500 entries / 128,000 characters); download the full log above. Keeps the last 100 completed attempts per project plus active runs. Legacy shared logs are kept separately.")}</p>
  </section>;
}

type Tool = { tool: string; calls: number; errors: number; timeouts: number; retries: number; durationMs: number; outputCharacters: number };
type Performance = { model: string; provider: string; configuration: string; parameters: string; runs: number; completed: number; failed: number; canceled: number; skipped: number; medianMs: number; p95Ms: number; inputTokens: number; outputTokens: number; totalTokens: number; requests: number; missingUsage: number; findings: number; tools: Tool[] };
export function ModelPerformance({ project }: { project: string }) {
  const [data, setData] = useState<Performance[]>([]), [options, setOptions] = useState<Performance[]>([]);
  const [from, setFrom] = useState(""), [to, setTo] = useState(""), [paired, setPaired] = useState(false);
  const [modelA, setModelA] = useState(""), [modelB, setModelB] = useState(""), [refresh, setRefresh] = useState(0);
  const [error, setError] = useState(""), [loading, setLoading] = useState(true);
  useEffect(() => { let active = true; api<Performance[]>(`/model-performance?project=${encodeURIComponent(project)}`).then(v => { if (active) setOptions(v); }).catch(e => { if (active) setError(e.message); }); return () => { active = false; }; }, [project, refresh]);
  useEffect(() => {
    let active = true; setLoading(true); setError("");
    const query = new URLSearchParams({ project, paired: String(paired) });
    if (from) query.set("from", new Date(from + "T00:00:00").toISOString());
    if (to) { const end = new Date(to + "T00:00:00"); end.setDate(end.getDate() + 1); query.set("to", end.toISOString()); }
    if (modelA) query.set("modelA", modelA); if (modelB) query.set("modelB", modelB);
    api<Performance[]>("/model-performance?" + query).then(v => { if (active) setData(v); }).catch(e => { if (active) setError(e.message); }).finally(() => { if (active) setLoading(false); });
    return () => { active = false; };
  }, [project, from, to, paired, modelA, modelB, refresh]);
  const choose = (label: string, value: string, change: (value: string) => void) => <label>{label}<select value={value} onChange={e => { change(e.target.value); setPaired(false); }}><option value="">{t("Все модели", "All models")}</option>{options.map(m => <option key={m.configuration} value={m.configuration}>{m.model} · {m.configuration.slice(0, 8)}</option>)}</select></label>;
  return <section aria-label={t("Сравнение моделей", "Model comparison")}>
    <div className="report-controls">
      <label>{t("С даты", "From")}<input type="date" value={from} onChange={e => setFrom(e.target.value)} /></label>
      <label>{t("По дату", "Through")}<input type="date" value={to} min={from} onChange={e => setTo(e.target.value)} /></label>
      {choose(t("Модель A / конфигурация", "Model A / configuration"), modelA, setModelA)}
      {choose(t("Модель B / конфигурация", "Model B / configuration"), modelB, setModelB)}
    </div>
    <div className="buttons"><label className="check"><input type="checkbox" disabled={!modelA || !modelB || modelA === modelB} checked={paired} onChange={e => setPaired(e.target.checked)} />{t("Только одинаковые коммиты", "Same commits only")}</label><button onClick={() => setRefresh(v => v + 1)}>{t("Обновить", "Refresh")}</button></div>
    <p className="muted">{t("Для сравнения одинаковых коммитов выберите две конфигурации. Медиана и p95 — время завершённых ревью. На одинаковых коммитах берём последнюю попытку каждой конфигурации. Число замечаний не измеряет качество.", "Choose two configurations to compare the same commits. Median and p95 measure completed reviews. Same-commit mode uses the latest attempt per configuration. Finding count does not measure quality.")}</p>
    {loading && <p role="status">{t("Загрузка статистики…", "Loading statistics…")}</p>}
    {error && <p className="error" role="alert">{error}</p>}
    {!loading && !error && !data.length && <p>{t("Нет запусков для выбранного сравнения. Измените период или модели.", "No runs match this comparison. Change the dates or models.")}</p>}
    {!loading && !error && data.length > 0 && <div className="performance-table" role="region" aria-label={t("Результаты сравнения", "Comparison results")} tabIndex={0}><table>
      <thead><tr>{[t("Модель", "Model"), t("Ревью", "Runs"), t("Завершено", "Completed"), t("Ошибки", "Failed"), t("Отмены", "Canceled"), t("Пропуски", "Skipped"), t("Медиана, с", "Median, s"), "p95, s", t("Токены / ревью", "Tokens / run"), t("Вызовы / ревью", "Calls / run")].map(h => <th key={h} scope="col">{h}</th>)}</tr></thead>
      <tbody>{data.map(m => <tr key={m.configuration}><th scope="row">{m.model}<small>{m.configuration.slice(0, 8)}</small></th><td>{m.runs}</td><td>{m.completed}</td><td>{m.failed}</td><td>{m.canceled}</td><td>{m.skipped}</td><td>{m.completed ? (m.medianMs / 1000).toFixed(1) : "—"}</td><td>{m.completed ? (m.p95Ms / 1000).toFixed(1) : "—"}</td><td>{Math.round(m.totalTokens / m.runs).toLocaleString()}{m.missingUsage > 0 ? " *" : ""}</td><td>{(m.tools.reduce((sum, tool) => sum + tool.calls, 0) / m.runs).toFixed(1)}</td></tr>)}</tbody>
    </table></div>}
    {!loading && !error && data.map(m => <details key={m.configuration} className="performance-details"><summary>{m.model} · {m.configuration.slice(0, 8)} — {t("инструменты и токены", "tools and tokens")}</summary>
      <p>{m.provider}</p><p>{t("Токены: вход / выход / всего", "Tokens: input / output / total")}: {m.inputTokens.toLocaleString()} / {m.outputTokens.toLocaleString()} / {m.totalTokens.toLocaleString()} · {t("Запросы", "Requests")}: {m.requests} · {t("Замечания", "Findings")}: {m.findings}</p>
      {m.missingUsage > 0 && <p>{t("Неполные данные токенов в запросах", "Requests with missing token usage")}: {m.missingUsage}. {t("Счётчики и средние могут быть занижены.", "Totals and averages may be understated.")}</p>}
      <div className="performance-table" role="region" aria-label={t("Статистика инструментов", "Tool statistics")} tabIndex={0}><table><thead><tr>{[t("Инструмент", "Tool"), t("Вызовы", "Calls"), t("Успехи", "Successes"), t("Ошибки", "Errors"), t("Таймауты", "Timeouts"), t("Повторы", "Retries"), t("Всего, с", "Total, s"), t("Символов ответа", "Output characters")].map(h => <th key={h} scope="col">{h}</th>)}</tr></thead><tbody>{m.tools.map(tool => <tr key={tool.tool}><th scope="row">{tool.tool}</th><td>{tool.calls}</td><td>{tool.calls - tool.errors}</td><td>{tool.errors}</td><td>{tool.timeouts}</td><td>{tool.retries}</td><td>{(tool.durationMs / 1000).toFixed(2)}</td><td>{tool.outputCharacters.toLocaleString()}</td></tr>)}</tbody></table></div>
      <details><summary>{t("Сохранённые параметры", "Saved parameters")}</summary><pre className="log">{JSON.stringify(JSON.parse(m.parameters), null, 2)}</pre></details>
    </details>)}
  </section>;
}
