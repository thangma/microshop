#!/bin/sh
# Start Ollama and make the embedding model present before the container says it is healthy
# (docs/INFRA.md sections 2 and 8, docs/PLAN.md P6.3).
#
# The image's own entrypoint would only serve; the model pull is the step that takes minutes on a
# first boot, and a `reco` that starts before it finishes would dead-letter every product event with
# a 404 from `/api/embeddings`. Serving first and pulling before exiting is what makes the compose
# healthcheck meaningful: `ollama list` answers as soon as the server is up, so the healthcheck also
# asks for the model itself.

set -eu

OLLAMA_EMBEDDING_MODEL="${OLLAMA_EMBEDDING_MODEL:-nomic-embed-text}"

ollama serve &
serve_pid=$!

# The server takes a second or two; `ollama list` is the readiness probe the compose healthcheck
# uses, so the pull waits for exactly the state that probe trusts.
until ollama list >/dev/null 2>&1; do
    sleep 1
done

printf 'ollama: pulling %s\n' "$OLLAMA_EMBEDDING_MODEL"
ollama pull "$OLLAMA_EMBEDDING_MODEL"

trap 'kill "$serve_pid" 2>/dev/null || true' TERM INT
wait "$serve_pid"
