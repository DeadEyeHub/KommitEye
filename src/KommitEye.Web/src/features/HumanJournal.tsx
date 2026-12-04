import { useEffect, useLayoutEffect, useRef, useState } from "react";
import { api } from "../api";
import { duration, t } from "../ui";

type Entry = { id: number; time: string; kind: string; message: string; callId: string | null;
  status: string | null; durationMs: number | null };
type ToolDetail = { arguments: string; result: string | null; error: string | null };

function pretty(text: string): string {
  if (!/^\s*[[{]/.test(text)) return text;
  try { return JSON.stringify(JSON.parse(text), null, 2); }
  catch { return text; }
}

function Payload({ text }: { text: string }) {
  const parts = text.split(/(^```(?:json)?[ \t]*\r?\n[\s\S]*?^```[ \t]*$)/gmi);
  return <>{parts.map((part, i) => {
    const value = part.trim();
    if (!value) return null;
    const body = i % 2 ? value.replace(/^```(?:json)?[ \t]*\r?\n/i, "").replace(/\r?\n```$/, "") : value;
    return <pre key={i} className={/^\s*[[{]/.test(body) || i % 2 ? "journal-code" : "journal-prose"}>{pretty(body)}</pre>;
  })}</>;
}

function RequestedCall({ line }: { line: string }) {
  try {
    const fn = JSON.parse(line)?.function;
    if (typeof fn?.name === "string")
      return <details><summary><code>{fn.name}</code> · {t("Аргументы", "Arguments")}</summary>
        <Payload text={typeof fn.arguments === "string" ? fn.arguments : JSON.stringify(fn.arguments ?? {})}/></details>;
  } catch {
    // An incomplete tool request still belongs in the conversation.
  }
  return <Payload text={line}/>;
}

function ModelReply({ message }: { message: string }) {
  const parts = message.replace(/\r\n/g, "\n").split(/\n\n(content|reasoning_content|reasoning|tool_calls|Unparsed response data \(incomplete or invalid\)):\n/);
  const error = parts[0].match(/^error: (.+)$/m)?.[1];
  const incomplete = parts[0].split("\n", 1)[0].endsWith("status=incomplete");
  return <>
    {(error || incomplete) && <p className="error">{error || t("Ответ прерван", "Incomplete response")}</p>}
    {parts.length === 1 && !error && !incomplete && <p>{t("Модель вернула пустой ответ.", "The model returned an empty response.")}</p>}
    {parts.map((kind, i) => {
      if (!(i % 2)) return null;
      const body = parts[i + 1].trim();
      if (kind === "content") return <Payload key={i} text={body}/>;
      if (kind === "tool_calls") return <div key={i}>{body.split("\n").filter(Boolean).map((line, n) => <RequestedCall key={n} line={line}/>)}</div>;
      const reasoning = kind.startsWith("reasoning");
      return <details key={i}><summary>{reasoning ? t("Рассуждение модели", "Model reasoning") : t("Неразобранный ответ", "Unparsed response")}</summary>
        <Payload text={body}/></details>;
    })}
  </>;
}

function ToolResult({ entry }: { entry: Entry }) {
  const [open, setOpen] = useState(false);
  const [detail, setDetail] = useState<ToolDetail>();
  const [error, setError] = useState("");
  useEffect(() => {
    if (!open || detail || !entry.callId) return;
    const controller = new AbortController();
    setError("");
    api<ToolDetail>(`/tool-calls/${encodeURIComponent(entry.callId)}`, undefined, controller.signal)
      .then(setDetail).catch(e => { if (!controller.signal.aborted) setError(e.message); });
    return () => controller.abort();
  }, [open, detail, entry.callId]);
  return <details onToggle={e => setOpen(e.currentTarget.open)}>
    <summary><code>{entry.message}</code> · {entry.status === "completed" ? t("Результат", "Result") : entry.status}
      {entry.durationMs != null && <> · {Math.round(entry.durationMs)} {t("мс", "ms")}</>}</summary>
    {open && (detail ? <>
      {detail.error && <p className="error">{detail.error}</p>}
      <details><summary>{t("Аргументы", "Arguments")}</summary><Payload text={detail.arguments}/></details>
      {detail.result != null && <Payload text={detail.result}/>}
    </> : <p role="status">{error || t("Загрузка…", "Loading…")}</p>)}
  </details>;
}

export function HumanJournal({ project }: { project: string }) {
  const [entries, setEntries] = useState<Entry[]>();
  const [error, setError] = useState("");
  const box = useRef<HTMLDivElement>(null);
  const follow = useRef(true);
  useEffect(() => {
    const controller = new AbortController();
    let latest: number | undefined, timer: number;
    async function refresh() {
      try {
        const path = `/projects/${encodeURIComponent(project)}/log/human` + (latest == null ? "" : `?latest=${latest}`);
        const result = await api<Entry[] | undefined>(path, undefined, controller.signal);
        if (controller.signal.aborted) return;
        if (result) {
          latest = result.at(-1)?.id;
          setEntries(result);
        }
        setError("");
      } catch (e) {
        if (!controller.signal.aborted) setError((e as Error).message);
      } finally {
        if (!controller.signal.aborted) timer = window.setTimeout(refresh, 2000);
      }
    }
    void refresh();
    return () => { controller.abort(); window.clearTimeout(timer); };
  }, [project]);
  useLayoutEffect(() => {
    if (follow.current && box.current) box.current.scrollTop = box.current.scrollHeight;
  }, [entries]);
  return <div className="log human-journal" ref={box} tabIndex={0} aria-label="Human-view" onScroll={e => {
    const el = e.currentTarget;
    follow.current = el.scrollTop + el.clientHeight >= el.scrollHeight - 8;
  }}>
    {error && <p role="alert" className="error">{error}</p>}
    {!error && !entries?.length && <p>{entries ? t("Событий пока нет.", "No events yet.") : t("Загрузка…", "Loading…")}</p>}
    {entries?.map(entry => {
      const model = entry.kind === "model" && entry.message.startsWith("MODEL response |");
      return <article key={entry.id}>
        <header><time dateTime={entry.time} title={new Date(entry.time).toLocaleString()}>{new Date(entry.time).toLocaleTimeString()}</time>
          <strong>{model ? t("Ответ модели", "Model response") : entry.kind === "tool" ? t("Инструмент", "Tool")
            : entry.kind === "model" ? t("Находка", "Finding") : t("Ревью", "Review")}</strong>
          {model && entry.durationMs != null && <span>{duration(entry.durationMs)}</span>}</header>
        {model ? <ModelReply message={entry.message}/> : entry.kind === "tool" ? <ToolResult entry={entry}/>
          : <p>{entry.message.replace(/ \| run=\d+(?= \||$)/, "")}</p>}
      </article>;
    })}
  </div>;
}
