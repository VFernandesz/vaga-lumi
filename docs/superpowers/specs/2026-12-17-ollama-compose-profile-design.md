# Ollama Compose profile — short design

**Intent.** A local model the owner can actually use: free, no key, the résumé never leaves the
machine. `docker compose --profile ollama up` adds it next to the stack. Decided in ADR 0026
("Next"), approved by the owner on 2026-12-17.

**Goals.**
- An `ollama` service behind the `ollama` profile; without the profile nothing changes.
- Rule 12 kept: the model server runs as a non-root user, `cap_drop: ALL`, `no-new-privileges`,
  read-only root filesystem, and publishes no port. The worker reaches it on the Compose network.
- The model server has no route to the internet (an `internal` network). Whatever sees the résumé
  cannot send it anywhere.
- The model named in `LLM_MODEL` is downloaded by a one-shot service on a network with egress,
  into the shared models volume, and skipped when already present, so `up` works offline after the
  first run.
- GPU optional: `compose.gpu.yaml`, added with `-f`, reserves NVIDIA GPUs for the model server.
  Not in the base file, because the reservation fails on machines without NVIDIA.

**Non-goals.** Choosing a model for the owner beyond a suggestion (`llama3.1:8b`); changing the
adapter; any port for Ollama on the host.

**Anti-goals.** The model server running as root; a pull on every start that fails without
internet; the base `compose up` breaking for someone who never asked for Ollama.

**Approaches.**
- *Root image as shipped, hardened by caps only*: simplest, breaks rule 12.
- *Non-root with a one-shot `chown` of the volume* (**chosen**): the only root step changes one
  directory's owner, with only `CAP_CHOWN`, no network, and exits.
- *A custom Dockerfile on top of the image*: one more image to build and maintain for the same
  result.

**Constraints.** CLAUDE.md rule 12; the image pinned to a version tag; `.env` is never read.

**Verification.** CI validates the Compose model with and without the profile and the GPU file.
The owner approved a real run on their machine (RTX 3060, 8 GB): pull the model, generate a
tailored résumé with the model, open the PDF.

**Left to the builder.** The uid, the exact pull script, the healthcheck.
