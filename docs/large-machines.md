# Run gannet on a large machine

How to use a 128 GB machine, such as an NVIDIA DGX Spark (Arm64, NVIDIA) or
an AMD Strix Halo (x86-64, AMD), for bigger models and faster runs.

**What was checked on real hardware:** nothing yet. Everything below comes
from reading gannet's code and the projects' own documentation. The settings
that gannet reads are cited from the code; the hardware steps are not tested.

## The GPU override

Compose has one override file for each kind of GPU. Add it with `-f`:

```
# NVIDIA, with the NVIDIA Container Toolkit installed
docker compose -f compose.yaml -f compose.nvidia.yaml --profile ollama up -d

# AMD, with ROCm
docker compose -f compose.yaml -f compose.amd.yaml --profile ollama up -d
```

`compose.amd.yaml` uses the `-rocm` build of the Ollama image and passes
`/dev/kfd` and `/dev/dri` through. Ollama reports native support for the
Strix Halo GPU (gfx1151) from version 0.18; that was not checked here.
Confirm with `docker compose exec ollama ollama ps` that the model is on the
GPU. If it is not, run a llama.cpp server with the Vulkan back end and use it
through the `OpenAICompatible` provider (below).

The gannet image is built for both `linux/amd64` and `linux/arm64`.

## Choose a main model and a fast model

Set a big model as `Gannet:Defaults:Main` and a smaller, quicker one as
`Gannet:Defaults:Fast`. The main model plans and writes; the fast one reads
sources, which is most of the calls. In Compose, set
`GANNET_OLLAMA_MODEL` and `GANNET_OLLAMA_FAST_MODEL` in `.env`.

## Raise the context window

gannet caps an Ollama model's window at 32,768 tokens, even when the model
was trained for more. Set `Gannet:Models:<name>:ContextWindow` higher to use
it. A larger window holds more sources at once and costs more memory.

## Read more sources at once

`Gannet:Runs:ModelConcurrency` (default 4) is how many model calls one run
makes at once. Raise it, and set Ollama's `OLLAMA_NUM_PARALLEL` to the same
number, or the calls queue inside Ollama. Raise `Gannet:Runs:MaxConcurrent`
to run more than one question at a time.

## Other servers

vLLM, llama.cpp, NVIDIA NIM and Lemonade serve an OpenAI-style API. Use the
`OpenAICompatible` provider with `Endpoint` set to the server's `/v1`
address. gannet asks the server for the context it is running with. These
servers do not report tool support, so set `SupportsTools` to `true` once
tool calling is switched on in the server (llama.cpp needs `--jinja`). Agent
mode needs tools and a window of at least 16,000 tokens.
