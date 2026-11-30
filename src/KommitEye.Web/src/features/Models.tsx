import { useEffect, useState } from "react";
import { api } from "../api";
import {
  t,
  ObjectFields,
  Action,
  Heading,
  type Data,
} from "../ui";
export function Models() {
  const [data, setData] = useState<Data | null>(null),
    [index, setIndex] = useState(0),
    [message, setMessage] = useState(""),
    [available, setAvailable] = useState<Data[]>([]),
    [clearKeys, setClearKeys] = useState<string[]>([]);
  const load = async () => {
    const next = await api("/models");
    setData(next);
    setIndex((current) => Math.max(0, Math.min(current, next.profiles.length - 1)));
    setClearKeys([]);
    setAvailable([]);
  };
  useEffect(() => {
    void load().catch((e) => setMessage(e.message));
  }, []);
  if (!data) return <p>{message || t("Загрузка…", "Loading…")}</p>;
  const profile = data.profiles[index]?.profile;
  const setProfile = (value: Data) =>
    setData({
      ...data,
      activeProfile: data.activeProfile === profile?.name ? value.name : data.activeProfile,
      profiles: data.profiles.map((p: Data, i: number) =>
        i === index ? { ...p, profile: value } : p,
      ),
    });
  return (
    <>
      <Heading
        title={t("Модели", "Models")}
        description={t(
          "Адрес модели должен быть доступен с сервера KommitEye.",
          "The model endpoint must be reachable from the KommitEye server.",
        )}
      />
      <section className="panel">
        <div className="buttons">
          <select
            aria-label={t("Профиль модели", "Model profile")}
            disabled={!profile}
            value={index}
            onChange={(e) => { setIndex(Number(e.target.value)); setAvailable([]); }}
          >
            {data.profiles.length === 0 && <option value={0}>{t("Нет профилей", "No profiles")}</option>}
            {data.profiles.map((p: Data, i: number) => (
              <option key={i} value={i}>
                {p.profile.name}
              </option>
            ))}
          </select>
          <button
            onClick={() => {
              const next = structuredClone(profile || data.defaultProfile);
              let number = 1;
              while (data.profiles.some((p: Data) => p.profile.name === "profile-" + number)) number++;
              next.name = "profile-" + number;
              next.apiKey = "";
              setData({
                ...data,
                activeProfile: data.activeProfile || next.name,
                profiles: [...data.profiles, { profile: next }],
              });
              setIndex(data.profiles.length);
              setAvailable([]);
              setMessage("");
            }}
          >
            {t("Добавить профиль", "Add profile")}
          </button>
          <button className="danger" disabled={!profile} onClick={() => {
            const remaining = data.profiles.filter((_: Data, i: number) => i !== index);
            const nextIndex = Math.max(0, Math.min(index, remaining.length - 1));
            setData({ ...data, profiles: remaining,
              activeProfile: data.activeProfile === profile.name ? remaining[nextIndex]?.profile.name || "" : data.activeProfile });
            setClearKeys((keys) => [...new Set([...keys, profile.name])]);
            setIndex(nextIndex);
            setAvailable([]);
            setMessage(t("Удаление применится после сохранения. Чтобы вернуть профиль, нажмите «Отмена».",
              "Deletion takes effect after saving. Choose Cancel to restore the profile."));
          }}>
            {t("Удалить профиль", "Delete profile")}
          </button>
        </div>
        {!profile && <p className="empty">{t(
          "Профилей моделей нет. Добавьте профиль для запуска проверок. Последний профиль можно удалить после остановки всех проектов.",
          "No model profiles. Add a profile to start reviews. Stop all projects before deleting the last profile.")}</p>}
        {profile && (
          <>
            <div className="form-grid">
              <ObjectFields
                value={profile}
                set={setProfile}
                keys={[
                  "name",
                  "endpoint",
                  "model",
                  "apiKey",
                  "apiKeyEnvironment",
                ]}
              />
            </div>
            <p className="muted">
              {data.profiles[index].apiKeyConfigured
                ? t(
                    "Ключ сохранён. Пустое поле оставляет его без изменений.",
                    "Key saved. Leave blank to keep it.",
                  )
                : t("API-ключ не сохранён.", "No API key saved.")}
            </p>
            <label className="check">
              <input
                type="checkbox"
                checked={clearKeys.includes(profile.name)}
                onChange={(e) =>
                  setClearKeys(
                    e.target.checked
                      ? [...clearKeys, profile.name]
                      : clearKeys.filter((n) => n !== profile.name),
                  )
                }
              />
              {t("Удалить сохранённый API-ключ", "Clear saved API key")}
            </label>
            <div className="buttons">
              <Action
                onClick={async () =>
                  setAvailable(await api("/models/discover", profile))
                }
              >
                {t("Получить список моделей", "Discover models")}
              </Action>
              {available.length > 0 && (
                <select
                  aria-label="Available models"
                  value={profile.model}
                  onChange={(e) =>
                    setProfile({ ...profile, model: e.target.value })
                  }
                >
                  {available.map((m) => (
                    <option key={m.id}>{m.id}</option>
                  ))}
                </select>
              )}
            </div>
            <label className="check">
              <input
                type="checkbox"
                checked={data.activeProfile === profile.name}
                onChange={() =>
                  setData({ ...data, activeProfile: profile.name })
                }
              />
              {t("Активный профиль", "Active profile")}
            </label>
            <p className="muted">
              {t(
                "Использовать эту модель и её параметры для проверок всех проектов. Выбор применяется после сохранения; текущая проверка продолжит работу с прежними настройками.",
                "Use this model and its parameters for reviews in all projects. The selection applies after saving; the current review keeps its existing settings.",
              )}
            </p>
            <label className="check">
              <input
                type="checkbox"
                checked={!!profile.parameters.disableThinking}
                onChange={(e) => setProfile({
                  ...profile, parameters: { ...profile.parameters, disableThinking: e.target.checked },
                })}
              />
              {t("Отключить размышления модели", "Disable model thinking")}
            </label>
            <details>
              <summary>
                {t(
                  "Параметры запросов и лимиты",
                  "Request parameters and limits",
                )}
              </summary>
              <div className="form-grid">
                <ObjectFields
                  value={profile.parameters}
                  set={(parameters) => setProfile({ ...profile, parameters })}
                  keys={Object.keys(profile.parameters).filter((key) => key !== "disableThinking")}
                />
              </div>
            </details>
            <div className="buttons">
              <Action
                onClick={async () => {
                  await api("/models/test", profile);
                  setMessage(
                    t("Модель отвечает", "Model connection successful"),
                  );
                }}
              >
                {t("Проверить подключение", "Test connection")}
              </Action>
            </div>
          </>
        )}
        <div className="buttons">
          <Action onClick={async () => {
            await api("/models", {
              revision: data.revision,
              activeProfile: data.activeProfile,
              profiles: data.profiles.map((p: Data) => p.profile),
              clearKeys,
            });
            await load();
            setMessage(t("Сохранено", "Saved"));
          }}>{t("Сохранить", "Save")}</Action>
          <Action onClick={async () => { await load(); setMessage(""); }}>{t("Отмена", "Cancel")}</Action>
        </div>
        <p role="status">{message}</p>
      </section>
    </>
  );
}
