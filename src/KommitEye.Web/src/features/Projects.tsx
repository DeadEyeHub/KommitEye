import { useEffect, useState } from "react";
import { api } from "../api";
import { RepositoryConnection } from "./RepositoryConnection";
import { BranchSelect } from "./BranchSelect";
import { CommitPicker } from "./CommitPicker";
import { LogView } from "./LogView";
import { HumanJournal } from "./HumanJournal";
import { ProjectLog } from "./ProjectLog";
import {
  t,
  language,
  requestId,
  Field,
  ObjectFields,
  Action,
  Heading,
  Modal,
  type Data,
} from "../ui";
export function Projects({ tick }: { tick: number }) {
  const [startConfirmation, setStartConfirmation] = useState<Data | null>(null);
  const [skipConfirmation, setSkipConfirmation] = useState<Data | null>(null);
  const [skipping, setSkipping] = useState(false);
  const [starting, setStarting] = useState(false);
  const [selection, setSelection] = useState(0);
  const [now, setNow] = useState(Date.now);
  useEffect(() => {
    const timer = window.setInterval(() => setNow(Date.now()), 1000);
    return () => window.clearInterval(timer);
  }, []);
  const [data, setData] = useState<Data>({
      projects: [],
      statuses: [],
      revision: 0,
    }),
    [error, setError] = useState(""),
    [edit, setEdit] = useState<Data | null>(null),
    [deleting, setDeleting] = useState<Data | null>(null),
    [selected, setSelected] = useState(""),
    [log, setLog] = useState(""),
    [details, setDetails] = useState(false),
    [human, setHuman] = useState(false),
    [logProject, setLogProject] = useState<Data | null>(null),
    [usage, setUsage] = useState<Data | null>(null);
  const load = () =>
    api("/projects")
      .then(setData)
      .catch((e) => setError(e.message));
  useEffect(() => {
    void load();
    api("/usage")
      .then(setUsage)
      .catch(() => {});
  }, [tick]);
  useEffect(() => {
    let active = true;
    if (selected && !human)
      api<string>(`/projects/${selected}/log?details=${details}`)
        .then((value) => {
          if (active) setLog(value);
        })
        .catch((e) => setError(e.message));
    return () => {
      active = false;
    };
  }, [selected, details, human, tick]);
  const fields = [
    "pollIntervalSeconds",
    "autoStart",
    "retryPartialReview",
    "pullEnabled",
    "updateSubmodulesAfterAdvance",
    "quietHoursEnabled",
    "quietHoursStart",
    "quietHoursEnd",
  ];
  const newProject = () =>
    setEdit({
      _revision: data.revision,
      projectId: "",
      displayName: "",
      repositoryPath: "",
      branchRef: "",
      pollIntervalSeconds: 60,
      autoStart: false,
      retryPartialReview: false,
      reviewExclusions: "",
      pullEnabled: true,
      fetchSubmodules: false,
      fetchSubmodulesAlways: false,
      updateSubmodulesAfterAdvance: true,
      quietHoursEnabled: false,
      quietHoursStart: "09:00",
      quietHoursEnd: "18:00",
      gitAuthenticationMode: "auto",
      sshPrivateKeyPath: "",
      plinkPath: "",
      language,
    });
  return (
    <>
      <Heading
        title={t("Проекты", "Projects")}
        description={t(
          "Проверки продолжаются, даже когда браузер закрыт.",
          "Reviews keep running when you close the browser.",
        )}
      >
        <button className="primary" onClick={newProject}>
          {t("Добавить проект", "Add project")}
        </button>
      </Heading>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {edit ? (
        <section className="panel">
          <h2>{t("Настройки проекта", "Project settings")}</h2>
          <Field
            name="displayName"
            value={edit.displayName}
            onChange={(displayName) => setEdit({ ...edit, displayName })}
          />
          <p>
            {t(
              "Пути и Git-ключи относятся к компьютеру сервера.",
              "Paths and Git keys refer to the server computer.",
            )}
          </p>
          <RepositoryConnection value={edit} set={setEdit} />
          <BranchSelect
            path={edit.repositoryPath}
            value={edit.branchRef}
            change={(branchRef) =>
              setEdit((current) =>
                current ? { ...current, branchRef } : current,
              )
            }
          />
          <div className="form-grid">
            <ObjectFields value={edit} set={setEdit} keys={fields} />
            <fieldset className="submodule-settings">
              <legend>{t("Получение сабмодулей", "Submodule fetch")}</legend>
              <Field name="fetchSubmodules" value={!!edit.fetchSubmodules}
                onChange={(value) => setEdit({ ...edit, fetchSubmodules: value })} />
              <label className="check">
                <input type="checkbox" checked={!!edit.fetchSubmodulesAlways} disabled={!edit.fetchSubmodules}
                  onChange={(e) => setEdit({ ...edit, fetchSubmodulesAlways: e.target.checked })} />
                {t("Всегда получать изменения (выключено: по необходимости)", "Always fetch changes (unchecked: on demand)")}
              </label>
              <small>{t("Работает при включённом fetch перед проверкой. Только для уже инициализированных сабмодулей; не клонирует новые.", "Requires fetch before each check. Applies to initialized submodules; does not clone new ones.")}</small>
            </fieldset>
            <label className="field">
              <span>{t("Язык отчётов", "Report language")}</span>
              <select
                value={edit.language}
                onChange={(e) => setEdit({ ...edit, language: e.target.value })}
              >
                <option value="ru">Русский</option>
                <option value="en">English</option>
              </select>
            </label>
          </div>
          <label className="field">
            <span>{t("Исключения из проверки", "Review exclusions")}</span>
            <textarea rows={6} maxLength={65536} spellCheck={false}
              aria-describedby="review-exclusions-help"
              value={edit.reviewExclusions || ""}
              placeholder={"generated/\nassets/*.png\n*.html\n!web/index.html"}
              onChange={(e) => setEdit({ ...edit, reviewExclusions: e.target.value })} />
          </label>
          <p id="review-exclusions-help" className="muted">
            {t("По одному правилу на строку. Пути от корня репозитория, с учётом регистра. generated/ — вся папка; assets/*.png — PNG в папке и подпапках; *.html — HTML везде; !web/index.html — проверить этот файл. Последнее совпавшее правило имеет приоритет. Пустое поле — проверять всё.",
              "One rule per line. Paths are relative to the repository root and case-sensitive. generated/ skips a folder; assets/*.png skips PNGs in that folder and subfolders; *.html skips HTML everywhere; !web/index.html includes that file. The last matching rule wins. Leave empty to review everything.")}
          </p>
          <div className="buttons">
            <Action
              onClick={async () => {
                validateSelection(edit);
                await api("/projects", {
                  revision: edit._revision,
                  settings: edit,
                });
                setEdit(null);
                await load();
              }}
            >
              {t("Сохранить", "Save")}
            </Action>
            <button onClick={() => setEdit(null)}>
              {t("Отмена", "Cancel")}
            </button>
          </div>
        </section>
      ) : (
        <>
          {usage && (
            <p className="muted">
              {t("Токенов сегодня", "Tokens today")}:{" "}
              {usage.today.tokens.toLocaleString()} · {t("Всего", "Total")}:{" "}
              {usage.total.tokens.toLocaleString()} ·{" "}
              {t("Запросов", "Requests")}:{" "}
              {usage.total.requests.toLocaleString()}
            </p>
          )}
          <div className="table-wrap">
            <table>
              <thead>
                <tr>
                  <th>{t("Проект / репозиторий", "Project / repository")}</th>
                  <th>{t("Состояние", "Status")}</th>
                  <th>{t("Коммит", "Commit")}</th>
                  <th>{t("Действия", "Actions")}</th>
                </tr>
              </thead>
              <tbody>
                {data.projects.map((p: Data) => {
                  const status =
                    data.statuses.find(
                      (s: Data) => s.projectId === p.projectId,
                    ) || {};
                  return (
                    <tr
                      key={p.projectId}
                      className={selected === p.projectId ? "selected" : ""}
                    >
                      <td>
                        <button
                          className="text-button"
                          onClick={() => {
                            setSelected(p.projectId);
                            setSelection(n => n + 1);
                          }}
                        >
                          {p.displayName || t("Без названия", "Untitled")}
                        </button>
                        <small>
                          {p.repositoryPath ||
                            t(
                              "Укажите папку репозитория",
                              "Set repository folder",
                            )}{" "}
                          · {p.branchRef || "—"}
                        </small>
                      </td>
                      <td className="project-status">
                        <span
                          className={
                            "badge " + (status.running ? "running" : "")
                          }
                        >
                          {status.running
                            ? t("Запущен", "Running")
                            : status.status === "failed"
                              ? t("Остановлен из-за ошибки", "Stopped with error")
                              : status.status === "completed"
                                ? t("Завершён", "Completed")
                                : t("Остановлен", "Stopped")}
                        </span>
                        {status.running && (
                          <small>
                            {projectStageLabel(status.stage)}
                            {status.remaining > 0
                              ? ` · ${t("Осталось коммитов", "Commits remaining")}: ${status.remaining}`
                              : ""}
                          </small>
                        )}
                        {status.running && status.nextRun && (
                          <small
                            className="countdown"
                            title={new Date(status.nextRun).toLocaleString()}
                          >
                            {countdown(status.nextRun, now)}
                          </small>
                        )}
                      </td>
                      <td className="mono">
                        {status.commit?.slice(0, 12) || "—"}
                      </td>
                      <td>
                        <div className="buttons">
                          <Action
                            onClick={async () => {
                              if (!status.running) {
                                validateSelection(p);
                                const info = await api<{ consecutiveSkips: number }>(`/projects/${p.projectId}/start-info`);
                                if (info.consecutiveSkips > 0) {
                                  setStartConfirmation({ ...p, count: info.consecutiveSkips, requestKey: requestId() });
                                  return;
                                }
                              }
                              await api(
                                `/projects/${p.projectId}/${status.running ? "stop" : "start"}`,
                                { requestKey: requestId() },
                              );
                              await load();
                            }}
                          >
                            {status.running
                              ? t("Остановить", "Stop")
                              : t("Запустить", "Start")}
                          </Action>
                          {status.skipJobId && !status.running && status.status === "failed" && (
                            <button onClick={() => setSkipConfirmation({ ...status, name: p.displayName || p.repositoryPath, branch: p.branchRef })}>
                              {t("Пропустить коммит", "Skip commit")}
                            </button>
                          )}
                          {status.submoduleTrustPath && !status.running && status.retrySha && <Action onClick={async () => {
                            await api(`/projects/${p.projectId}/trust-and-repeat`, { path: status.submoduleTrustPath, requestKey: requestId(), sha: status.retrySha });
                            await load();
                          }}>
                            {t("Доверять подмодулю", "Trust submodule")} {status.submoduleTrustPath}
                            {" · "}{t("повторить", "retry")} {status.retrySha.slice(0, 8)}
                          </Action>}
                          <button
                            disabled={status.running}
                            onClick={() =>
                              setEdit({ ...p, _revision: data.revision })
                            }
                          >
                            {t("Настроить", "Configure")}
                          </button>
                          <button
                            className="danger"
                            disabled={status.running}
                            title={
                              status.running
                                ? t(
                                    "Сначала остановите проект",
                                    "Stop the project first",
                                  )
                                : undefined
                            }
                            onClick={() =>
                              setDeleting({ ...p, _revision: data.revision })
                            }
                          >
                            {t("Удалить", "Delete")}
                          </button>
                          <button onClick={() => setLogProject(p)}>
                            {t("Логи", "Logs")}
                          </button>
                        </div>
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
          {!data.projects.length && (
            <p className="empty">
              {t(
                "Добавьте первый репозиторий для проверки.",
                "Add your first repository to start reviewing.",
              )}
            </p>
          )}
          {selected && (
            <section className="panel">
              <h2>{t("Выбранный проект", "Selected project")}</h2>
              <CommitPicker key={JSON.stringify([selected, selection, data.projects.find((p: Data) => p.projectId === selected)?.branchRef, data.projects.find((p: Data) => p.projectId === selected)?.repositoryPath])}
                project={selected}
                onReview={async sha => {
                  await api(`/projects/${selected}/reviews`, { requestKey: requestId(), sha });
                  await load();
                }}
                onStart={async sha => {
                  await api(`/projects/${selected}/start-commit`, { requestKey: requestId(), sha });
                  setError(t("Начальный коммит сохранён. Нажмите «Запустить».", "Starting commit saved. Click Start."));
                }} />
              <div className="buttons">
                <Action
                  disabled={data.statuses.some((s: Data) => s.projectId === selected && s.running)}
                  onClick={async () => {
                    await api(`/projects/${selected}/reviews/all-branches`, { requestKey: requestId() });
                    await load();
                  }}
                >
                  {t("Запустить все ветки", "Review all branches")}
                </Action>
              </div>
              <p className="muted">{t(
                "Проверить последний коммит каждой известной локальной и удалённой ветки. Одинаковые коммиты проверяются один раз. Остановить очередь можно кнопкой «Остановить».",
                "Review the latest commit of every known local and remote branch. Identical commits are reviewed once. Use Stop to cancel the queue.",
              )}</p>
              <div className="section-heading">
                <h2>{t("Журнал", "Journal")}</h2>
                <div className="journal-options">
                <label className="check">
                  <input
                    type="checkbox"
                    checked={details}
                    disabled={human}
                    onChange={(e) => setDetails(e.target.checked)}
                  />
                  {t("Подробный лог модели", "Detailed model log")}
                </label>
                <label className="check">
                  <input type="checkbox" checked={human} onChange={e => setHuman(e.target.checked)} />
                  Human-view
                </label>
                </div>
              </div>
              {human ? <HumanJournal key={selected} project={selected}/> :
                <LogView key={`${selected}:${selection}:${details}`} text={log || t("Событий пока нет.", "No events yet.")} />}
            </section>
          )}
        </>
      )}
      {skipConfirmation && (
        <Modal titleId="skip-commit-title" onClose={() => { if (!skipping) setSkipConfirmation(null); }}>
          <h2 id="skip-commit-title">{t("Пропустить коммит", "Skip commit")} {skipConfirmation.commit.slice(0, 12)}?</h2>
          <p>{skipConfirmation.name} · {skipConfirmation.branch}</p>
          {skipConfirmation.skipAdvancesBranch && <p>{t(
            "Локальная ветка и рабочая копия обновятся до этого коммита.",
            "The local branch and working copy will advance to this commit.",
          )}</p>}
          <p>{t(
            "Проект останется остановленным. Нажмите «Запустить», чтобы продолжить со следующего коммита.",
            "The project will stay stopped. Press Start to continue with the next commit.",
          )}</p>
          <div className="buttons">
            <button autoFocus disabled={skipping} onClick={() => setSkipConfirmation(null)}>{t("Отмена", "Cancel")}</button>
            <Action onClick={async () => {
              setSkipping(true);
              try {
                await api(`/projects/${skipConfirmation.projectId}/skip-commit`, {
                  jobId: skipConfirmation.skipJobId, sha: skipConfirmation.commit,
                });
                setSkipConfirmation(null);
                await load();
              } finally { setSkipping(false); }
            }}>{t("Пропустить коммит", "Skip commit")}</Action>
          </div>
        </Modal>
      )}
      {startConfirmation && (
        <Modal titleId="start-reset-title" onClose={() => { if (!starting) setStartConfirmation(null); }}>
          <h2 id="start-reset-title">{t("Сбросить счётчик и запустить?", "Reset counter and start?")}</h2>
          <p>{startConfirmation.displayName || startConfirmation.repositoryPath}</p>
          <p>{t("Пропусков подряд:", "Consecutive skips:")} {startConfirmation.count}.
            {" "}{t("При запуске счётчик сбросится до 0, и проверка продолжится. Ранее пропущенные коммиты автоматически перепроверяться не будут.",
              "Starting resets the counter to 0 and resumes review. Previously skipped commits will not be rechecked automatically.")}</p>
          <div className="buttons">
            <button autoFocus disabled={starting} onClick={() => setStartConfirmation(null)}>{t("Отмена", "Cancel")}</button>
            <Action onClick={async () => {
              setStarting(true);
              try {
                await api(`/projects/${startConfirmation.projectId}/start`, {
                  requestKey: startConfirmation.requestKey, resetSkipCounter: true,
                });
                setStartConfirmation(null);
                await load();
              } finally { setStarting(false); }
            }}>{t("Сбросить и запустить", "Reset and start")}</Action>
          </div>
        </Modal>
      )}
      {deleting && (
        <Modal titleId="delete-project-title" onClose={() => setDeleting(null)}>
          <h2 id="delete-project-title">
            {t("Удалить проект?", "Delete project?")}
          </h2>
          <p>
            {deleting.displayName ||
              deleting.repositoryPath ||
              t("Без названия", "Untitled")}
          </p>
          <p>
            {t(
              "Проект будет удалён из списка. Репозиторий, отчёты, логи и история проверок сохранятся.",
              "The project will be removed from the list. Repository files, reports, logs and review history will be kept.",
            )}
          </p>
          <div className="buttons">
            <Action
              danger
              onClick={async () => {
                await api(`/projects/${deleting.projectId}/delete`, {
                  revision: deleting._revision,
                });
                if (selected === deleting.projectId) {
                  setSelected("");
                  setLog("");
                }
                setDeleting(null);
                await load();
              }}
            >
              {t("Удалить проект", "Delete project")}
            </Action>
            <button onClick={() => setDeleting(null)}>
              {t("Отмена", "Cancel")}
            </button>
          </div>
        </Modal>
      )}
      {logProject && (
        <ProjectLog
          id={logProject.projectId}
          name={logProject.displayName || logProject.repositoryPath}
          close={() => setLogProject(null)}
        />
      )}
    </>
  );
}

function projectStageLabel(stage: string) {
  const labels: Record<string, string> = {
    idle: t("Запуск проекта", "Starting project"),
    CheckingRepository: t("Проверка репозитория и новых коммитов", "Checking repository for new commits"),
    WaitingForChanges: t("Ожидание следующей проверки репозитория", "Waiting for the next repository check"),
    Started: t("Начало проверки коммита", "Starting commit review"),
    PreparingDiff: t("Подготовка изменений коммита", "Preparing commit changes"),
    AgentStarted: t("Анализ коммита", "Analyzing commit"),
    Request: t("Отправка запроса модели", "Sending request to model"),
    Waiting: t("Ожидание ответа модели", "Waiting for model response"),
    Response: t("Обработка ответа модели", "Processing model response"),
    Parsing: t("Разбор результата проверки", "Parsing review result"),
    Report: t("Сохранение отчёта", "Saving report"),
    SavingCursor: t("Сохранение позиции проверки", "Saving review position"),
    Completed: t("Проверка коммита завершена", "Commit review completed"),
    Failed: t("Ошибка проверки", "Review failed"),
    Canceled: t("Остановка проекта", "Stopping project"),
    Tool: t("Модель изучает код", "Model is inspecting code"),
    ToolRejected: t("Запрос инструмента отклонён", "Tool request rejected"),
    FormatCorrection: t("Исправление формата ответа", "Correcting response format"),
    ScheduledPause: t("Пауза по расписанию", "Paused by schedule"),
    ModelUnavailable: t("Модель временно недоступна", "Model temporarily unavailable"),
  };
  return labels[stage] || t("Выполняется", "Working");
}

function validateSelection(project: Data) {
  if (!project.repositoryPath?.trim())
    throw new Error(
      t(
        "Выберите папку репозитория в настройках проекта.",
        "Select a repository folder in project settings.",
      ),
    );
  if (!project.branchRef?.trim())
    throw new Error(
      t(
        "Выберите ветку в настройках проекта перед запуском проверки.",
        "Select a branch in project settings before starting a review.",
      ),
    );
}

function countdown(nextRun: string, now: number) {
  const deadline = Date.parse(nextRun);
  if (!Number.isFinite(deadline)) return "";
  const seconds = Math.max(0, Math.ceil((deadline - now) / 1000));
  if (seconds === 0)
    return t("Ожидание следующей проверки…", "Waiting for the next check…");
  const hours = Math.floor(seconds / 3600);
  const minutes = Math.floor((seconds % 3600) / 60);
  const time = [hours, minutes, seconds % 60]
    .map((part) => String(part).padStart(2, "0"))
    .join(":");
  return t("До следующей проверки: ", "Next check in: ") + time;
}
