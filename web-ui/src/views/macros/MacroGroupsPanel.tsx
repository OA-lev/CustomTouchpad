import { useEffect, useMemo, useState } from "preact/hooks";
import { bridgeCall } from "../../bridge/client";
import type { MacroGroupDto, TouchpadMapSnapshot } from "../../bridge/types";
import { useI18n } from "../../i18n";

interface MacroGroupsPanelProps {
  snapshot: TouchpadMapSnapshot;
  onSnapshotUpdated: (next: TouchpadMapSnapshot) => void;
  onError: (message: string | null) => void;
}

export function MacroGroupsPanel({
  snapshot,
  onSnapshotUpdated,
  onError
}: MacroGroupsPanelProps) {
  const { t, te } = useI18n();
  const groups: MacroGroupDto[] = snapshot.macroGroups ?? [];
  const [selectedGroupId, setSelectedGroupId] = useState<string>(groups[0]?.id ?? "");
  const [newGroupName, setNewGroupName] = useState("");
  const [renameInput, setRenameInput] = useState("");
  const [confirmDelete, setConfirmDelete] = useState(false);
  const [showAddPicker, setShowAddPicker] = useState(false);
  const [addSearch, setAddSearch] = useState("");
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    if (groups.length > 0 && !groups.some((g) => g.id === selectedGroupId)) {
      setSelectedGroupId(groups[0].id);
    }
    setConfirmDelete(false);
  }, [groups, selectedGroupId]);

  const activeGroup = groups.find((g) => g.id === selectedGroupId) ?? groups[0] ?? null;

  useEffect(() => {
    setRenameInput(activeGroup?.name ?? "");
    setConfirmDelete(false);
    setShowAddPicker(false);
    setAddSearch("");
  }, [activeGroup?.id, activeGroup?.name]);

  const groupMacros = useMemo(
    () =>
      activeGroup
        ? snapshot.macros.filter((m) => (m.groupId ?? "") === activeGroup.id)
        : [],
    [snapshot.macros, activeGroup]
  );

  const assignableMacros = useMemo(() => {
    if (!activeGroup || activeGroup.locked) return [];
    const q = addSearch.trim().toLowerCase();
    return snapshot.macros
      .filter((m) => m.available && !m.isBuiltIn && (m.groupId ?? "") !== activeGroup.id)
      .filter((m) => !q || m.name.toLowerCase().includes(q))
      .sort((a, b) => a.name.localeCompare(b.name));
  }, [snapshot.macros, activeGroup, addSearch]);

  async function handleAddGroup() {
    const name = newGroupName.trim();
    if (!name) {
      onError(t("macro.groups.errEmptyName"));
      return;
    }
    setBusy(true);
    onError(null);
    try {
      const res = await bridgeCall<{ savedId: string; snapshot: TouchpadMapSnapshot }>(
        "map.saveMacroGroup",
        { name }
      );
      onSnapshotUpdated(res.snapshot);
      setSelectedGroupId(res.savedId);
      setNewGroupName("");
    } catch (err: unknown) {
      onError(err instanceof Error ? te(err.message) : t("macro.groups.errAdd"));
    } finally {
      setBusy(false);
    }
  }

  async function handleRenameGroup() {
    if (!activeGroup || activeGroup.locked) return;
    const name = renameInput.trim();
    if (!name) {
      onError(t("macro.groups.errEmptyName"));
      return;
    }
    setBusy(true);
    onError(null);
    try {
      const res = await bridgeCall<{ savedId: string; snapshot: TouchpadMapSnapshot }>(
        "map.saveMacroGroup",
        { id: activeGroup.id, name }
      );
      onSnapshotUpdated(res.snapshot);
    } catch (err: unknown) {
      onError(err instanceof Error ? te(err.message) : t("macro.groups.errRename"));
    } finally {
      setBusy(false);
    }
  }

  async function handleDeleteGroup() {
    if (!activeGroup || activeGroup.locked) return;
    setBusy(true);
    onError(null);
    try {
      const res = await bridgeCall<{ snapshot: TouchpadMapSnapshot }>("map.deleteMacroGroup", {
        id: activeGroup.id
      });
      onSnapshotUpdated(res.snapshot);
      setConfirmDelete(false);
      setSelectedGroupId(res.snapshot.macroGroups?.[0]?.id ?? "");
    } catch (err: unknown) {
      onError(err instanceof Error ? te(err.message) : t("macro.groups.errDelete"));
    } finally {
      setBusy(false);
    }
  }

  async function handleAssign(macroId: string, groupId: string) {
    setBusy(true);
    onError(null);
    try {
      const res = await bridgeCall<{ snapshot: TouchpadMapSnapshot }>("map.assignMacroGroup", {
        macroId,
        groupId
      });
      onSnapshotUpdated(res.snapshot);
    } catch (err: unknown) {
      onError(err instanceof Error ? te(err.message) : t("macro.groups.errAssign"));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div class="macro-groups-layout">
      <aside class="macro-groups-sidebar" aria-label={t("macro.groups.aria")}>
        <div class="macro-groups-head">
          <h3 class="section-title">{t("macro.groups.title")}</h3>
        </div>

        <div class="macro-groups-list">
          {groups.map((g) => {
            const active = g.id === activeGroup?.id;
            return (
              <button
                key={g.id}
                type="button"
                class={`macro-group-item${active ? " is-active" : ""}${g.locked ? " is-locked" : ""}`}
                onClick={() => setSelectedGroupId(g.id)}
              >
                <span class="macro-group-item-name">
                  {g.name}
                  {g.locked ? <span class="macro-builtin-badge">{t("macro.groups.locked")}</span> : null}
                </span>
                <span class="tools-count-badge num">{g.count}</span>
              </button>
            );
          })}
        </div>

        <div class="macro-group-create">
          <input
            type="text"
            class="form-input"
            placeholder={t("macro.groups.newPlaceholder")}
            maxLength={80}
            value={newGroupName}
            disabled={busy}
            onInput={(e) => setNewGroupName((e.target as HTMLInputElement).value)}
            onKeyDown={(e) => {
              if (e.key === "Enter") void handleAddGroup();
            }}
          />
          <button
            type="button"
            class="btn btn--primary btn--compact"
            disabled={busy}
            onClick={() => void handleAddGroup()}
          >
            {t("macro.groups.add")}
          </button>
        </div>
      </aside>

      <section class="macro-groups-detail" aria-label={t("macro.groups.detailAria")}>
        {!activeGroup ? (
          <p class="macro-lib-empty">{t("macro.groups.emptySelect")}</p>
        ) : (
          <>
            <div class="macro-groups-detail-head">
              {activeGroup.locked ? (
                <div class="macro-groups-locked-title">
                  <h3 class="section-title" style={{ color: "var(--success)" }}>
                    {activeGroup.name}
                  </h3>
                  <span class="macro-builtin-badge">{t("macro.groups.builtInLocked")}</span>
                </div>
              ) : (
                <div class="macro-groups-rename-row">
                  <input
                    type="text"
                    class="form-input"
                    value={renameInput}
                    maxLength={80}
                    disabled={busy}
                    aria-label={t("macro.groups.nameAria")}
                    onInput={(e) => setRenameInput((e.target as HTMLInputElement).value)}
                    onKeyDown={(e) => {
                      if (e.key === "Enter") void handleRenameGroup();
                    }}
                  />
                  <button
                    type="button"
                    class="btn btn--compact"
                    disabled={busy || renameInput.trim() === activeGroup.name}
                    onClick={() => void handleRenameGroup()}
                  >
                    {t("macro.groups.rename")}
                  </button>
                  {confirmDelete ? (
                    <div class="macro-inline-confirm">
                      <span>{t("macro.groups.deleteConfirm")}</span>
                      <button
                        type="button"
                        class="btn btn--danger btn--compact"
                        disabled={busy}
                        onClick={() => void handleDeleteGroup()}
                      >
                        {t("macro.groups.yesDelete")}
                      </button>
                      <button
                        type="button"
                        class="btn btn--compact"
                        disabled={busy}
                        onClick={() => setConfirmDelete(false)}
                      >
                        {t("common.cancel")}
                      </button>
                    </div>
                  ) : (
                    <button
                      type="button"
                      class="btn btn--danger btn--compact"
                      disabled={busy}
                      onClick={() => setConfirmDelete(true)}
                    >
                      {t("macro.groups.deleteGroup")}
                    </button>
                  )}
                </div>
              )}
            </div>

            <div class="macro-groups-section">
              <div class="macro-groups-section-title">
                {t("macro.groups.inGroup", { count: groupMacros.length })}
              </div>
              {groupMacros.length === 0 ? (
                <div class="macro-lib-empty">{t("macro.groups.emptyGroup")}</div>
              ) : (
                <div class="macro-groups-macro-list">
                  {groupMacros.map((m) => (
                    <div key={m.id} class={`macro-groups-macro-row${m.isBuiltIn ? " is-builtin" : ""}`}>
                      <div class="macro-groups-macro-copy">
                        <span
                          class="macro-groups-macro-name"
                          style={m.isBuiltIn ? { color: "var(--success)", fontWeight: 600 } : undefined}
                        >
                          {m.name}
                        </span>
                        <span class="gs-bind-row-kind">{m.kindLabel}</span>
                      </div>
                      {!activeGroup.locked && !m.isBuiltIn ? (
                        <button
                          type="button"
                          class="btn btn--ghost btn--compact"
                          disabled={busy}
                          onClick={() => void handleAssign(m.id, "")}
                        >
                          {t("macro.groups.remove")}
                        </button>
                      ) : null}
                    </div>
                  ))}
                </div>
              )}
            </div>

            {!activeGroup.locked ? (
              <div class="macro-groups-section">
                {!showAddPicker ? (
                  <div>
                    <button
                      type="button"
                      class="btn btn--primary"
                      disabled={busy}
                      onClick={() => {
                        setAddSearch("");
                        setShowAddPicker(true);
                      }}
                    >
                      + {t("macro.groups.addToGroup")}
                    </button>
                  </div>
                ) : (
                  <>
                    <div class="macro-groups-section-head">
                      <span class="macro-groups-section-title">{t("macro.groups.addToGroup")}</span>
                      <div style={{ display: "flex", gap: "8px", alignItems: "center" }}>
                        <input
                          type="search"
                          class="form-input macro-groups-search"
                          placeholder={t("macro.groups.filterPlaceholder")}
                          value={addSearch}
                          onInput={(e) => setAddSearch((e.target as HTMLInputElement).value)}
                        />
                        <button
                          type="button"
                          class="btn btn--ghost btn--compact"
                          onClick={() => {
                            setShowAddPicker(false);
                            setAddSearch("");
                          }}
                        >
                          {t("common.close")}
                        </button>
                      </div>
                    </div>
                    {assignableMacros.length === 0 ? (
                      <div class="macro-lib-empty">{t("macro.groups.noAssignable")}</div>
                    ) : (
                      <div class="macro-groups-macro-list">
                        {assignableMacros.map((m) => {
                          const fromName = groups.find((g) => g.id === m.groupId)?.name;
                          return (
                            <div
                              key={m.id}
                              class="macro-groups-macro-row"
                              style={{ cursor: busy ? "default" : "pointer" }}
                              onClick={() => {
                                if (!busy) void handleAssign(m.id, activeGroup.id);
                              }}
                            >
                              <div class="macro-groups-macro-copy">
                                <span class="macro-groups-macro-name">{m.name}</span>
                                <span class="gs-bind-row-kind">
                                  {fromName ? `${fromName} · ${m.kindLabel}` : `${t("gms.ungrouped")} · ${m.kindLabel}`}
                                </span>
                              </div>
                              <button
                                type="button"
                                class="btn btn--compact"
                                disabled={busy}
                                onClick={(e) => {
                                  e.stopPropagation();
                                  void handleAssign(m.id, activeGroup.id);
                                }}
                              >
                                {t("macro.groups.add")}
                              </button>
                            </div>
                          );
                        })}
                      </div>
                    )}
                  </>
                )}
              </div>
            ) : null}
          </>
        )}
      </section>
    </div>
  );
}
