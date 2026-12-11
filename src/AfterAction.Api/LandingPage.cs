namespace AfterAction.Api;

/// <summary>
/// Static HTML for the root landing page. Intentionally self-contained: no
/// external assets and no scripts, so the page renders the same offline and
/// inside the container. Served by GET / in Program.cs.
/// </summary>
internal static class LandingPage
{
    public const string Html = """
        <!doctype html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>AfterAction</title>
        <style>
        body { font-family: system-ui, -apple-system, "Segoe UI", sans-serif; max-width: 780px; margin: 3rem auto; padding: 0 1.25rem; line-height: 1.55; color: #1a202c; background: #fbfcfd; }
        h1 { margin-bottom: 0.2rem; }
        h2 { margin-top: 2rem; font-size: 1.1rem; }
        .tagline { color: #4a5568; margin-top: 0.2rem; }
        pre { background: #1a202c; color: #e2e8f0; padding: 0.9rem 1rem; border-radius: 8px; overflow-x: auto; font-size: 0.85rem; line-height: 1.45; }
        code { font-family: ui-monospace, "Cascadia Mono", Menlo, Consolas, monospace; }
        .note { background: #fffaf0; border-left: 4px solid #d69e2e; padding: 0.65rem 0.9rem; border-radius: 4px; font-size: 0.93rem; }
        .links a { margin-right: 1rem; }
        footer { margin-top: 2.5rem; color: #718096; font-size: 0.85rem; }
        a { color: #2b6cb0; }
        </style>
        </head>
        <body>
        <h1>AfterAction</h1>
        <p class="tagline">A retrieval-augmented root-cause-analysis agent on .NET 8. It ingests past postmortems and runbooks, then answers incident questions with grounded, cited answers.</p>

        <p class="note">Before you click around: this service scales to zero when idle, so the first request after a quiet period takes roughly half a minute while the container wakes up and rebuilds the sample corpus. AfterAction runs on Azure Container Apps and the companion demo below runs on Render, so both links behave the same way: legitimate, just slow to wake.</p>

        <h2>Try it</h2>
        <p>Both endpoints accept JSON. Examples against the live demo:</p>
        <pre><code>curl -X POST https://afteraction.proudmeadow-31eb3141.eastus.azurecontainerapps.io/api/v1/search \
          -H "Content-Type: application/json" \
          -d '{"query": "pool exhaustion", "topK": 3}'

        curl -X POST https://afteraction.proudmeadow-31eb3141.eastus.azurecontainerapps.io/api/v1/ask \
          -H "Content-Type: application/json" \
          -d '{"question": "what caused the checkout pool exhaustion?"}'</code></pre>

        <h2>Companion project</h2>
        <p>incident-triage-engine turns raw cloud error logs into severity-graded incident reports, feeding the same webhook contract AfterAction answers questions about. Its live demo runs on Render: <a href="https://incident-triage-engine-cb9m.onrender.com/">incident-triage-engine demo</a>.</p>

        <h2>Links</h2>
        <p class="links"><a href="https://github.com/davioc/after-action-rca">Repository</a><a href="https://github.com/davioc/after-action-rca/blob/main/CHANGELOG.md">Changelog</a><a href="https://github.com/davioc/after-action-rca/blob/main/ROADMAP.md">Roadmap</a><a href="https://github.com/davioc/after-action-rca/blob/main/docs/deploy.md">Deploy runbook</a></p>

        <footer>MIT licensed. Answers are grounded only in retrieved corpus sections; when nothing relevant is found the API says so instead of guessing.</footer>
        </body>
        </html>
        """;
}