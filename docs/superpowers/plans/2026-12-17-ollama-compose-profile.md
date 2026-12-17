# Ollama Compose Profile Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task.

**Goal:** `docker compose --profile ollama up` runs a local model the worker can use, under rule 12.

**Architecture:** Three services behind the `ollama` profile — `ollama-volume` (one-shot `chown`, no network), `ollama-pull` (one-shot, egress network, pulls `LLM_MODEL` unless present), `ollama` (server, non-root, `internal` network only). The worker joins the internal network. `compose.gpu.yaml` adds the GPU reservation.

**Tech Stack:** Docker Compose, `ollama/ollama` pinned tag, GitHub Actions.

**Spec:** `docs/superpowers/specs/2026-12-17-ollama-compose-profile-design.md`

## Global Constraints

- No `ports` on any Ollama service. Base `docker compose config` output for the default services unchanged except the worker's networks.
- Interpolation must not fail without the profile: `LLM_MODEL` is read with `:-`, the pull script fails with a clear message when empty.
- Ollama uid/gid `10001`; `HOME` and the runtime scratch on tmpfs; models on the `ollama-models` volume.

## Review Focus

1. No `.env` model / empty `LLM_MODEL` with the profile → the pull service exits non-zero with a message saying so.
2. Second `up` with no internet and the model present → starts (pull skipped).
3. `docker compose up` without the profile → the same five behaviours CI already probes.
4. Inside the `ollama` container, `id -u` is not 0 and an outbound request fails.
5. A machine without NVIDIA → base file and profile start; only `-f compose.gpu.yaml` needs the GPU.

---

### Task 1: Services and CI check

- [ ] Add the services, networks and volume to `compose.yaml`; add `compose.gpu.yaml`.
- [ ] `docker compose config -q`, `--profile ollama config -q`, and with `-f compose.gpu.yaml`: exit 0.
- [ ] CI "Container images" job: validate the same three models.
- [ ] Commit `feat: add an optional Ollama profile to Compose`.

### Task 2: Real run on the owner's machine

- [ ] With the owner's `.env` overridden only by environment for `LLM_PROVIDER=Ollama`, `LLM_MODEL=llama3.1:8b`, `LLM_ENDPOINT=http://ollama:11434`: `up` with the profile and the GPU file.
- [ ] Prove Review Focus 4 (`id -u`, outbound request fails) and that the GPU is used (`ollama ps`).
- [ ] Generate a tailored résumé with the model through the API as the signed-in owner, or ask the owner to click it; open the PDF.

### Task 3: Documentation

- [ ] READMEs (both), ADR 0026 "Next", ARCHITECTURE.md, PLAN.md; commit `docs: document the Ollama profile`.
