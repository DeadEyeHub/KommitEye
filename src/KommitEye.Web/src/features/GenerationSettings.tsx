import { t, type Data } from "../ui";

export const generationKeys = ["generation", "disableThinking", "temperature", "topP", "maxTokens"];

export function stageNames(): Record<string, string> {
  return {
    review: t("Основное ревью", "Main review"),
    packet: t("Проверка пакета", "Packet review"),
    crossFile: t("Проверка связей между файлами", "Cross-file review"),
    audit: t("Аудит находок", "Finding audit"),
    repair: t("Исправление формата", "Format repair"),
    skip: t("Решение о пропуске", "Skip decision"),
    connection: t("Проверка подключения", "Connection test"),
  };
}

export function GenerationSettings({ parameters, set, presets, recommended }: {
  parameters: Data; set: (value: Data) => void; presets: Data[]; recommended: Data;
}) {
  const options = parameters.generation ?? {};
  const update = (patch: Data, main: Data = {}) =>
    set({ ...parameters, ...main, generation: { ...options, ...patch } });
  const auto = t("Авто (сервер)", "Auto (server)");
  const names: Record<string, string> = {
    off: t("Быстрый", "Fast"), low: t("Сбалансированный", "Balanced"),
    high: t("Глубокий", "Deep"), xhigh: t("Максимальный", "Maximum"),
  };
  const stages = stageNames();
  function effort(key: string, label: string) {
    const main = key === "effort";
    const current = main && parameters.disableThinking ? "legacy" : options[key] ?? "";
    return <label className="field" key={key}>
      <span>{label}</span>
      <select value={current} onChange={(event) => {
        const value = event.target.value;
        update({ [key]: value === "legacy" ? null : value || null },
          main ? { disableThinking: value === "legacy" } : {});
      }}>
        <option value="">{main ? auto : t("Как в профиле", "Use profile")}</option>
        {Object.keys(names).map((value) => <option key={value} value={value}>{value}</option>)}
        {main && <option value="legacy">{t("Выкл. для старых моделей", "Off for older models")} (enable_thinking)</option>}
      </select>
    </label>;
  }
  function numeric(key: string, label: string, help: string, min: number, max?: number, integer = false) {
    const main = generationKeys.includes(key);
    const value = (main ? parameters : options)[key];
    return <label className="field" key={key}>
      <span>{label}</span>
      <input type="number" step={integer ? 1 : "any"} min={min} max={max}
        placeholder={main || key.startsWith("thinking") ? "0" : auto}
        value={value ?? ""} onChange={(event) => {
          const raw = event.target.value;
          const next = raw === "" ? (main || key.startsWith("thinking") ? 0 : null) : Number(raw);
          if (main) set({ ...parameters, [key]: next });
          else update({ [key]: next });
        }}/>
      <small className="muted">{help}</small>
    </label>;
  }
  return <div className="generation">
    <h3>{t("Генерация ответа", "Response generation")}</h3>
    <div className="buttons" role="group" aria-label="Qwen 4">
      <strong>Qwen 4</strong>
      {presets.map(({ temperature, topP, ...preset }) =>
        <button key={preset.effort} type="button" onClick={() =>
          update(preset, { temperature, topP, disableThinking: false })}>
          {names[preset.effort]} · {preset.effort}
        </button>)}
    </div>
    <p className="muted">{t("Пресет задаёт глубину и параметры выборки. Настройки отдельных этапов имеют приоритет.",
      "Presets set reasoning effort and sampling. Stage overrides take priority.")}</p>
    <div className="form-grid">
      {effort("effort", t("Глубина размышлений", "Reasoning effort"))}
      <label className="field">
        <span>{t("Сохранять размышления в контексте", "Preserve reasoning in context")}</span>
        <select value={String(options.preserveThinking ?? "")} onChange={(event) =>
          update({ preserveThinking: event.target.value === "" ? null : event.target.value === "true" })}>
          <option value="">{auto}</option>
          <option value="true">{t("Да", "Yes")}</option>
          <option value="false">{t("Нет", "No")}</option>
        </select>
      </label>
    </div>
    <details>
      <summary>{t("Глубина по этапам", "Reasoning by stage")}</summary>
      <div className="form-grid">{Object.entries(stages).map(([key, label]) => effort(key, label))}</div>
      <div className="buttons">
        <button type="button" onClick={() => update(Object.fromEntries(Object.keys(stages).map(key => [key, recommended[key]])))}>
          {t("Применить рекомендованные уровни", "Use recommended levels")}
        </button>
        <button type="button" onClick={() => update(Object.fromEntries(Object.keys(stages).map(key => [key, null])))}>
          {t("Все как в профиле", "Use profile for all")}
        </button>
      </div>
    </details>
    <details>
      <summary>{t("Параметры выборки и длина ответа", "Sampling and output length")}</summary>
      <div className="form-grid">
        {numeric("temperature", t("Температура", "Temperature"), t("Случайность выбора токенов, 0–2.", "Sampling randomness, 0–2."), 0, 2)}
        {numeric("topP", "Top P", t("Суммарная вероятность кандидатов, 0.01–1.", "Cumulative candidate probability, 0.01–1."), 0.01, 1)}
        {numeric("topK", "Top K", t("Число наиболее вероятных кандидатов, от 1.", "Number of top candidates, at least 1."), 1, 2147483647, true)}
        {numeric("minP", "Min P", t("Порог относительно самого вероятного токена, 0–1.", "Threshold relative to the most likely token, 0–1."), 0, 1)}
        {numeric("presencePenalty", "Presence penalty", t("Штраф за уже встречавшиеся токены, −2…2.", "Penalizes previously used tokens, −2 to 2."), -2, 2)}
        {numeric("frequencyPenalty", "Frequency penalty", t("Штраф с учётом частоты токена, −2…2.", "Weights the penalty by token frequency, −2 to 2."), -2, 2)}
        {numeric("repetitionPenalty", "Repetition penalty", t("Множитель больше 0. При 1 штраф отключён.", "Positive multiplier. Set 1 to disable."), 0)}
        {numeric("maxTokens", t("Максимум токенов ответа", "Max output tokens"), t("0 — лимит сервера.", "0 uses the server limit."), 0, 2000000, true)}
      </div>
    </details>
    <details>
      <summary>{t("Защита от долгих размышлений", "Reasoning limits")}</summary>
      <div className="form-grid">
        {numeric("thinkingSeconds", t("Время, секунды", "Time in seconds"), t("От первого фрагмента рассуждений в потоке до ответа или вызова. 0 отключает таймер.", "From the first streamed reasoning fragment to an answer or tool call. 0 disables the timer."), 0, 86400, true)}
        {numeric("thinkingCharacters", t("Объём, символы", "Length in characters"), t("Сумма полей рассуждений до ответа или вызова. 0 отключает лимит.", "Combined reasoning before an answer or tool call. 0 disables the limit."), 0, 32000000, true)}
      </div>
      <label className="check"><input type="checkbox" checked={options.retryLower ?? true}
        onChange={(event) => update({ retryLower: event.target.checked })}/>
        {t("При превышении лимита повторить один раз с меньшей глубиной", "Retry once at lower effort when a limit is reached")}
      </label>
    </details>
  </div>;
}
