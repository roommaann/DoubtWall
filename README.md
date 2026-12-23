# Doubt Wall — Anonymous Live Classroom Q&A

**Doubt Wall** lets students post lecture or lab questions anonymously, upvote classmates' doubts so the highest-impact questions rise live on the teacher's projector, and get instant answers from an AI grounded in the uploaded course outline and past answered doubts.

## Architecture Overview

- **Database (3 tables in local SQLite)**: `Users`, `Sessions`, `Doubts` (`UpvoteCount` + `VotedByUserIdsJson`).
- **REST API**: `/api/auth`, `/api/sessions`, `/api/sessions/{id}/doubts`, `/api/doubts/{id}/upvote`, `/api/doubts/{id}/answer`, `/api/sessions/{id}/ask-ai`, `/api/dashboard/stats`.
- **Real-time SignalR**: `DoubtHub` (`/hubs/doubts`) broadcasts live ranking updates on every new doubt, upvote, AI answer, and teacher answer.
- **Caching**: `IMemoryCache` caches each session's ranked doubt list and invalidates on every new doubt, upvote, AI update, or answer.
- **Background Queue**: `Channel<DoubtJob>` + `DoubtAiWorker` processes each new doubt against the course outline and embeds answered doubts.
- **Semantic Kernel + RAG**: Uses `Microsoft.SemanticKernel` (`CourseKnowledgePlugin`) over `Session.CourseOutlineText` and answered `Doubts` (works 100% offline with local vector embeddings + extractive synthesis, or optionally connects to OpenAI when `AI:ApiKey` is set).
- **Dashboard (PWA)**: Installable offline-ready Progressive Web App with `manifest.json`, `sw.js`, local session/doubt offline cache, summary cards, live top-doubts chart, and a filterable doubts table.

## Demo Accounts (Seeded on Startup)

| Role | Username | Password | Capabilities |
| :--- | :--- | :--- | :--- |
| **Student** | `student` | `student123` | Join sessions, post anonymous doubts, upvote once, Ask AI |
| **Teacher** | `teacher` | `teacher123` | Create sessions, upload course outline text, mark doubts answered, PWA Dashboard |
| **Admin** | `admin` | `admin123` | Full teacher access + user role management |

## Database: Local SQLite (Default) or Supabase PostgreSQL

By default, Doubt Wall uses local SQLite (`doubwall.db`) so it runs immediately offline.

To connect **Supabase**:
1. In your Supabase project, go to **Project Settings → Database → Connection string** (URI) and copy the `postgresql://...` URI.
2. Paste it into `src/DoubtWall.Api/appsettings.json` under `"ConnectionStrings": { "Supabase": "postgresql://..." }` (or set the `SUPABASE_DB_URL` environment variable).
3. *(Optional)* Run `supabase/schema.sql` in the **Supabase SQL Editor**—or just start the app and EF Core will auto-create and seed `"Users"`, `"Sessions"`, and `"Doubts"` in Supabase automatically. The topbar badge switches to **`DB: Supabase PostgreSQL`**.

## AI Provider: Local RAG (Default), Groq API, or OpenAI

- **Local Semantic Kernel RAG (default)**: Runs 100% offline with zero API keys using `CourseKnowledgePlugin`.
- **Groq API (fast cloud LLM)**: Paste your Groq key into `src/DoubtWall.Api/appsettings.json` under `"AI": { "GroqApiKey": "gsk_..." }` (default model `openai/gpt-oss-20b` via `https://api.groq.com/openai/v1`) or set the `GROQ_API_KEY` environment variable.
- **OpenAI**: Set `"AI": { "ApiKey": "sk-..." }` or `OPENAI_API_KEY`.

## Run Locally

```powershell
dotnet test DoubtWall.slnx
dotnet run --project src/DoubtWall.Api
```

Open `http://localhost:5000` (or the URL printed by Kestrel).

## Run with Docker

```powershell
docker build -t doubtwall .
docker run -p 8080:8080 -v doubtwall_data:/app/data doubtwall
```

Then open `http://localhost:8080` from your laptop and share your LAN IP (`http://<your-ip>:8080`) with classmates in your lab session (`NET-204`).

## Later List

- Anonymous display aliases / toggleable named mode
- Per-topic tags on doubts
- Exporting a session summary (Markdown / PDF)
