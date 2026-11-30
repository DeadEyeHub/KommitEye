import { useEffect, useRef, useState } from "react";
import { api } from "../api";
import { t, type Data } from "../ui";

type AvailableModel = { id: string; maxModelLength: number | null };

export function ModelDiscovery({ profile, select }: { profile: Data; select: (profile: Data) => void }) {
  const [models, setModels] = useState<AvailableModel[]>([]);
  const [loading, setLoading] = useState(false);
  const [loaded, setLoaded] = useState(false);
  const [connecting, setConnecting] = useState<string | null>(null);
  const [status, setStatus] = useState("");
  const [error, setError] = useState("");
  const discovery = useRef<AbortController | null>(null);
  const connection = useRef<AbortController | null>(null);
  const selected = useRef<string | null>(null);
  useEffect(() => () => { discovery.current?.abort(); connection.current?.abort(); }, []);
  useEffect(() => {
    // A manual edit must not inherit the connection result of the previous model.
    if (selected.current !== null && selected.current !== profile.model) {
      connection.current?.abort();
      selected.current = null;
      setConnecting(null); setStatus(""); setError("");
    }
  }, [profile.model]);

  async function discover() {
    discovery.current?.abort();
    const request = new AbortController();
    discovery.current = request;
    setLoading(true); setLoaded(false); setModels([]); setError(""); setStatus("");
    try {
      const result = await api<AvailableModel[]>("/models/discover", profile, request.signal);
      if (!request.signal.aborted) { setModels(result); setLoaded(true); }
    } catch (e) {
      if (!request.signal.aborted) setError((e as Error).message);
    } finally {
      if (!request.signal.aborted) setLoading(false);
    }
  }

  async function connect(model: AvailableModel) {
    connection.current?.abort();
    const request = new AbortController();
    connection.current = request;
    const next = { ...profile, model: model.id };
    selected.current = model.id;
    setConnecting(model.id); setError(""); setStatus("");
    select(next);
    try {
      await api("/models/test", next, request.signal);
      if (!request.signal.aborted)
        setStatus(t("Подключение проверено: ", "Connection verified: ") + model.id + ". " +
          t("Модель выбрана. Нажмите «Сохранить», чтобы применить профиль.", "Model selected. Save to apply the profile."));
    } catch (e) {
      if (!request.signal.aborted)
        setError(t("Модель выбрана, но подключиться не удалось: ", "Model selected, but connection failed: ") + (e as Error).message);
    } finally {
      if (!request.signal.aborted) setConnecting(null);
    }
  }

  return <section className="model-discovery" aria-label={t("Модели на сервере", "Models on the server")}>
    <button disabled={loading || connecting !== null} onClick={() => void discover()}>
      {loading ? t("Получение моделей…", "Loading models…") : t("Получить список моделей", "Discover models")}
    </button>
    {loaded && models.length === 0 && <p role="status">{t(
      "Список моделей не получен. Повторите запрос или введите название модели вручную.",
      "No model list received. Try again or enter the model name manually.")}</p>}
    {models.length > 0 && <>
      <p>{t("Выберите модель — поле «Модель» заполнится автоматически, и начнётся проверка подключения. Endpoint и API-ключ берутся из текущего профиля.",
        "Choose a model to fill the Model field and test the connection automatically. The current profile's endpoint and API key are used.")}</p>
      <ul className="discovered-models">
        {models.map(model => <li key={model.id}>
          <button className="discovered-model" aria-pressed={profile.model === model.id}
            disabled={connecting !== null} onClick={() => void connect(model)}>
            <span className="discovered-model-name">{model.id}</span>
            {model.maxModelLength != null && <small>{t("Контекст: ", "Context: ")}{model.maxModelLength.toLocaleString()} {t("токенов", "tokens")}</small>}
            <span>{connecting === model.id ? t("Подключение…", "Connecting…") :
              profile.model === model.id ? t("Выбрана · проверить снова", "Selected · test again") : t("Выбрать и подключить", "Select and connect")}</span>
          </button>
        </li>)}
      </ul>
    </>}
    {status && <p role="status">{status}</p>}
    {error && <p className="error" role="alert">{error}</p>}
  </section>;
}
