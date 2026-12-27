import test from "node:test";
import assert from "node:assert/strict";
import {
  createApiAdapter,
  authApi,
  ApiError,
  subscribeToSessionExpiry,
} from "../src/data/api.ts";

const apiAdapter = createApiAdapter();
const user = {
  id: "user-id",
  displayName: "Test Analyst",
  email: "analyst@example.com",
  createdAtUtc: "2026-09-20T00:00:00Z",
};
const jsonResponse = (body, status = 200) =>
  new Response(JSON.stringify(body), {
    status,
    headers: { "Content-Type": "application/json" },
  });

async function withFetch(mock, action) {
  const original = globalThis.fetch;
  globalThis.fetch = mock;
  try {
    await action();
  } finally {
    globalThis.fetch = original;
  }
}

test("API adapter preserves CSV, TSV and null source formats for datasets and dashboard sources", async () => {
  const sources = ["CSV", "TSV", null].map((sourceFormat, index) => ({
    id: `source-${index}`,
    name: `Dataset ${index}`,
    datasetType: "Original",
    sourceFormat,
  }));
  await withFetch(
    async (url) => {
      if (url.startsWith("/api/datasets?")) {
        return jsonResponse({
          items: sources,
          page: 1,
          pageSize: 25,
          totalCount: 3,
          totalPages: 1,
        });
      }
      assert.equal(url, "/api/dashboards/overview");
      return jsonResponse({ id: "overview", datasets: sources });
    },
    async () => {
      assert.deepEqual((await apiAdapter.listDatasets()).items, sources);
      assert.deepEqual(
        (await apiAdapter.getDashboard("overview")).datasets,
        sources,
      );
    },
  );
});

test("auth operations use the exact backend contracts and include cookies", async () => {
  const requests = [];
  await withFetch(
    async (url, options) => {
      requests.push({ url, options });
      if (url.endsWith("/register")) return jsonResponse(user, 201);
      if (url.endsWith("/me")) return jsonResponse(user);
      if (url.endsWith("/registration-status"))
        return jsonResponse({ status: "Confirmed" });
      return new Response(null, { status: 204 });
    },
    async () => {
      await authApi.login(user.email, "Example1!", false);
      assert.deepEqual(
        await authApi.register(user.displayName, user.email, "Example1!"),
        user,
      );
      await authApi.confirmEmail(user.id, "a+b/=");
      assert.deepEqual(await authApi.registrationStatus(), {
        status: "Confirmed",
      });
      await authApi.completeRegistration();
      await authApi.resendConfirmation(user.email);
      await authApi.forgotPassword(user.email);
      await authApi.resetPassword(user.id, "a+b/=", "Example2!");
      assert.deepEqual(await authApi.me(), user);
      await authApi.logout();
    },
  );
  assert.deepEqual(
    requests.map(({ url }) => url),
    [
      "/api/auth/login",
      "/api/auth/register",
      "/api/auth/confirm-email",
      "/api/auth/registration-status",
      "/api/auth/complete-registration",
      "/api/auth/resend-confirmation",
      "/api/auth/forgot-password",
      "/api/auth/reset-password",
      "/api/auth/me",
      "/api/auth/logout",
    ],
  );
  assert.ok(requests.every(({ options }) => options.credentials === "include"));
  assert.ok(
    requests.every(({ options }) => options.signal instanceof AbortSignal),
  );
  assert.deepEqual(
    requests
      .filter(({ options }) => options.body)
      .map(({ options }) => JSON.parse(options.body)),
    [
      { email: user.email, password: "Example1!", rememberMe: false },
      {
        displayName: user.displayName,
        email: user.email,
        password: "Example1!",
      },
      { userId: user.id, token: "a+b/=" },
      { email: user.email },
      { email: user.email },
      { userId: user.id, token: "a+b/=", newPassword: "Example2!" },
    ],
  );
  assert.ok(
    requests
      .filter(
        ({ url }) =>
          !url.endsWith("/me") && !url.endsWith("/registration-status"),
      )
      .every(({ options }) => options.method === "POST"),
  );
});

test("only protected-request 401 responses report expired sessions", async () => {
  let expired = 0;
  const unsubscribe = subscribeToSessionExpiry(() => {
    expired++;
  });
  const incorrect = { detail: "The email or password is incorrect." };
  try {
    await withFetch(
      async () => jsonResponse(incorrect, 401),
      async () => {
        for (const action of [
          () => authApi.login(user.email, "incorrect", false),
          () => authApi.register(user.displayName, user.email, "Example1!"),
          () => authApi.registrationStatus(),
          () => authApi.completeRegistration(),
          () => authApi.confirmEmail(user.id, "expired-token"),
        ])
          await assert.rejects(
            action(),
            (error) =>
              error instanceof ApiError &&
              error.status === 401 &&
              error.message === incorrect.detail,
          );
        assert.equal(expired, 0);
        for (const action of [
          () => apiAdapter.listDashboards(),
          () => apiAdapter.getDataset("dataset-id"),
          () => authApi.me(),
          () => authApi.logout(),
        ])
          await assert.rejects(
            action(),
            (error) => error instanceof ApiError && error.status === 401,
          );
        assert.equal(expired, 4);
        unsubscribe();
        await assert.rejects(authApi.me(), ApiError);
        assert.equal(expired, 4);
      },
    );
  } finally {
    unsubscribe();
  }
});

test("a broken expiry subscriber does not hide the original API failure", async () => {
  let notified = false;
  const unsubscribeBroken = subscribeToSessionExpiry(() => {
    throw new Error("Subscriber failure");
  });
  const unsubscribeHealthy = subscribeToSessionExpiry(() => {
    notified = true;
  });
  try {
    await withFetch(
      async () => new Response(null, { status: 401 }),
      async () => {
        await assert.rejects(
          authApi.me(),
          (error) => error instanceof ApiError && error.status === 401,
        );
        assert.equal(notified, true);
      },
    );
  } finally {
    unsubscribeBroken();
    unsubscribeHealthy();
  }
});

test("network failures, timeouts and server errors reject without expiring sessions or substituting demo data", async () => {
  let expired = 0;
  const unsubscribe = subscribeToSessionExpiry(() => {
    expired++;
  });
  try {
    await withFetch(
      async () => {
        throw new TypeError("Failed to fetch");
      },
      async () => {
        await assert.rejects(
          apiAdapter.listDashboards(),
          (error) =>
            error instanceof ApiError &&
            error.status === 0 &&
            /Cannot reach the server/.test(error.message),
        );
      },
    );
    await withFetch(
      async () => {
        throw new DOMException("The operation timed out", "TimeoutError");
      },
      async () => {
        await assert.rejects(
          authApi.me(),
          (error) =>
            error instanceof ApiError &&
            error.status === 0 &&
            /too long/.test(error.message),
        );
      },
    );
    await withFetch(
      async () => new Response("<html>Unavailable</html>", { status: 503 }),
      async () => {
        await assert.rejects(
          apiAdapter.listDashboards(),
          (error) =>
            error instanceof ApiError &&
            error.status === 503 &&
            /server could not/.test(error.message),
        );
      },
    );
    assert.equal(expired, 0);
  } finally {
    unsubscribe();
  }
});

test("validation problems preserve useful backend messages", async () => {
  await withFetch(
    async () =>
      jsonResponse(
        { errors: { Name: ["Dashboard name cannot be empty."] } },
        400,
      ),
    async () => {
      await assert.rejects(
        apiAdapter.createDashboard(""),
        (error) =>
          error instanceof ApiError &&
          error.status === 400 &&
          error.message === "Dashboard name cannot be empty.",
      );
    },
  );
});

test("delimited import uses session revisions and requires explicit confirmation", async () => {
  const file = new File(["region,revenue\nEurope,42"], "sales.csv", {
    type: "text/csv",
  });
  const accepted = {
    datasetId: "dataset-id",
    datasetVersionId: "version-id",
    importJobId: "job-id",
  };
  const base = "/api/datasets/import-sessions";
  const requests = [];
  await withFetch(
    async (url, options) => {
      requests.push(url);
      assert.equal(options.credentials, "include");
      assert.equal(options.headers["X-Aperture-Request"], "fetch");
      if (url === base + "/csv" || url === base + "/tsv") {
        assert.ok(options.body instanceof FormData);
        assert.equal(
          options.body.get("file").name,
          url.endsWith("csv") ? file.name : "input.TSV",
        );
        assert.equal(options.headers["Content-Type"], undefined);
        return jsonResponse({ id: "session", revision: 1 }, 201);
      }
      if (url === base + "/session/preview") {
        assert.deepEqual(JSON.parse(options.body), {
          expectedRevision: 1,
          configuration: null,
        });
        return jsonResponse({ revision: 2 });
      }
      if (url === base + "/session/validate") {
        assert.deepEqual(JSON.parse(options.body), {
          expectedRevision: 2,
          columnTypes: ["VARCHAR", "BIGINT"],
        });
        return jsonResponse({ revision: 3 });
      }
      if (url === base + "/session/confirm") {
        assert.deepEqual(JSON.parse(options.body), {
          expectedRevision: 3,
          datasetName: "Sales",
        });
        return jsonResponse(accepted, 202);
      }
      assert.equal(url, base + "/session");
      assert.equal(options.method, "DELETE");
      return new Response(null, { status: 204 });
    },
    async () => {
      const imports = apiAdapter.importSessions;
      const session = await imports.upload(file);
      const preview = await imports.preview(session.id, session.revision, null);
      const validated = await imports.validate(session.id, preview.revision, [
        "VARCHAR",
        "BIGINT",
      ]);
      assert.equal(requests.length, 3);
      assert.deepEqual(
        await imports.confirm(session.id, validated.revision, "Sales"),
        accepted,
      );
      const tsv = await imports.upload(new File(["x\ty"], "input.TSV"));
      await imports.cancel(tsv.id);
      assert.equal(requests.length, 6);
    },
  );
});

test("import validation exposes the damaged record and distinguishes expired sessions and stale revisions", async () => {
  for (const [status, code] of [
    [422, "csv_structural_issues"],
    [404, undefined],
    [409, "import_session_conflict"],
  ]) {
    await withFetch(
      async () =>
        jsonResponse(
          {
            code,
            detail: "Check the file.",
            diagnostics:
              status === 422
                ? { issues: [{ recordNumber: 3, kind: "MissingFields" }] }
                : undefined,
          },
          status,
        ),
      async () => {
        await assert.rejects(
          apiAdapter.importSessions.validate("id", 1, ["VARCHAR"]),
          (error) =>
            error instanceof ApiError &&
            error.status === status &&
            error.code === code &&
            (status !== 422 || error.message.includes("Record 3")),
        );
      },
    );
  }
});

test("raw fragment selection preserves CRLF and UTF-16 offsets after leading lines", async () => {
  const { sourceSelection } = await import("../src/data/importSessions.ts");
  const raw = {
    offset: 45,
    text: "😀\r\nA\r\nB",
    revision: 3,
    isTruncated: false,
  };
  await withFetch(
    async (url, options) => {
      assert.equal(
        url,
        "/api/datasets/import-sessions/id/raw-preview?encoding=Utf8&skipLeadingLines=2&offset=45",
      );
      assert.ok(options.signal);
      return jsonResponse(raw);
    },
    async () => {
      const result = await apiAdapter.importSessions.rawPreview(
        "id",
        { encoding: "Utf8", skipLeadingLines: 2 },
        45,
        new AbortController().signal,
      );
      assert.deepEqual(sourceSelection(result, 3, 5), {
        offset: 49,
        originalText: "A\r\n",
      });
    },
  );
});

test("manual schema and repairs preserve all numeric diagnostics and the current revision", async () => {
  const issues = [
    {
      recordNumber: 104,
      column: 1,
      columnName: "Id",
      targetType: "DOUBLE",
      sourceValue: "9007199254740993",
      kind: "NumericPrecisionLoss",
    },
    {
      recordNumber: 105,
      column: 1,
      columnName: "Id",
      targetType: "DOUBLE",
      sourceValue: "1e309",
      kind: "NumericOutOfRange",
    },
  ];
  const repairs = {
    repairOptions: { skipBlankRecords: true },
    manualCorrections: [{ recordNumber: 2, skip: false, replacement: "17" }],
    fragmentCorrections: [
      { offset: 10, originalText: '""', replacement: "12" },
    ],
  };
  await withFetch(
    async (url, options) => {
      const body = JSON.parse(options.body);
      if (url.endsWith("/preview")) {
        assert.deepEqual(body.columnNames, ["Id"]);
        return jsonResponse({ revision: 2, isSchemaOnly: true });
      }
      assert.deepEqual(body, {
        expectedRevision: 2,
        columnTypes: ["DOUBLE"],
        ...repairs,
      });
      return jsonResponse(
        {
          code: "value_validation_failed",
          valueDiagnostics: { issueCount: 2, issues },
        },
        422,
      );
    },
    async () => {
      const imports = apiAdapter.importSessions;
      const preview = await imports.preview("id", 1, { delimiter: null }, [
        "Id",
      ]);
      assert.equal(preview.isSchemaOnly, true);
      await assert.rejects(
        imports.validate("id", preview.revision, ["DOUBLE"], {
          ...repairs,
          fragmentCorrections: [
            { ...repairs.fragmentCorrections[0], id: "local-key" },
          ],
        }),
        (error) => {
          assert.deepEqual(error.valueDiagnostics.issues, issues);
          return error.status === 422;
        },
      );
    },
  );
});

test("import preview preserves encoding alternatives and retries inference with the selected encoding", async () => {
  const alternatives = [
    { encoding: "Windows1250", text: "Espańa" },
    { encoding: "Windows1252", text: "España" },
  ];
  await withFetch(
    async (url, options) => {
      assert.ok(url.endsWith("/preview"));
      const body = JSON.parse(options.body);
      if (!body.encoding)
        return jsonResponse({ code: "AmbiguousEncoding", alternatives }, 422);
      assert.deepEqual(body, {
        expectedRevision: 1,
        configuration: null,
        encoding: "Windows1252",
      });
      return jsonResponse({ revision: 2, rows: [["España"]] });
    },
    async () => {
      const imports = apiAdapter.importSessions;
      await assert.rejects(imports.preview("id", 1, null), (error) => {
        assert.equal(error.code, "AmbiguousEncoding");
        assert.deepEqual(error.alternatives, alternatives);
        return true;
      });
      const preview = await imports.preview(
        "id",
        1,
        null,
        undefined,
        "Windows1252",
      );
      assert.deepEqual(preview.rows, [["España"]]);
    },
  );
});

test("dashboard pagination and query results are mapped from actual API responses", async () => {
  const requested = [];
  const page = {
    items: [{ id: "one", name: "First", createdAtUtc: "2026-11-26T00:00:00Z" }],
    page: 1,
    pageSize: 25,
    totalCount: 25,
    totalPages: 2,
  };
  await withFetch(
    async (url, options) => {
      requested.push(url);
      if (url.includes("page=1")) return jsonResponse(page);
      assert.deepEqual(JSON.parse(options.body), {
        groupByColumn: "region",
        measureColumn: "revenue",
        aggregation: "Sum",
      });
      return jsonResponse({ items: [{ label: "Europe", value: 42 }] });
    },
    async () => {
      assert.deepEqual(await apiAdapter.listDashboards(), page);
      assert.deepEqual(
        await apiAdapter.query("dataset-id", {
          groupByColumn: "region",
          measureColumn: "revenue",
          aggregation: "Sum",
        }),
        [{ label: "Europe", value: 42 }],
      );
    },
  );
  assert.deepEqual(requested, [
    "/api/dashboards?page=1&pageSize=25",
    "/api/datasets/dataset-id/query",
  ]);
});

test("responses from an ended session cannot populate the next session or report expiry", async () => {
  const ended = new AbortController();
  const oldAdapter = createApiAdapter(ended.signal);
  const nextAdapter = createApiAdapter(new AbortController().signal);
  const pending = [];
  let expired = 0;
  const unsubscribe = subscribeToSessionExpiry(() => expired++);
  try {
    await withFetch(
      async (url, options) =>
        new Promise((resolve) => pending.push({ url, options, resolve })),
      async () => {
        const lateData = oldAdapter.getDataset("old");
        const lateUnauthorized = oldAdapter.listDashboards();
        assert.equal(pending.length, 2);
        ended.abort();
        const newData = nextAdapter.getDataset("new");
        assert.equal(pending.length, 3);
        assert.ok(
          pending.slice(0, 2).every(({ options }) => options.signal.aborted),
        );
        assert.equal(pending[2].options.signal.aborted, false);
        pending[0].resolve(jsonResponse({ id: "old" }));
        pending[1].resolve(jsonResponse({}, 401));
        pending[2].resolve(jsonResponse({ id: "new" }));
        await assert.rejects(lateData, { name: "AbortError" });
        await assert.rejects(lateUnauthorized, { name: "AbortError" });
        await assert.rejects(oldAdapter.getDataset("old"), {
          name: "AbortError",
        });
        assert.deepEqual(await newData, { id: "new" });
        assert.equal(expired, 0);
        assert.equal(pending.length, 3);
      },
    );
  } finally {
    unsubscribe();
  }
});

test("thumbnail adapter preserves binary payload, publication condition and HTTP cache", async () => {
  const calls = [];
  const image = new Blob([new Uint8Array([5, 6, 8])], { type: "image/webp" });
  await withFetch(
    async (url, options) => {
      calls.push({ url, options });
      if (options.method === "PUT")
        return jsonResponse({ publicationId: "pub-1" });
      return new Response(image);
    },
    async () => {
      const result = await apiAdapter.publishDashboardThumbnail(
        "board",
        image,
        {
          visualRevision: 7,
          previousPublicationId: null,
        },
      );
      assert.deepEqual(result, { publicationId: "pub-1" });
      const read = await apiAdapter.getDashboardThumbnail(
        "board",
        result.publicationId,
      );
      assert.equal(read.type, "image/webp");
      assert.deepEqual(await read.bytes(), await image.bytes());
    },
  );

  const [upload, download] = calls;
  assert.equal(upload.url, "/api/dashboards/board/thumbnail");
  assert.equal(upload.options.method, "PUT");
  assert.equal(upload.options.credentials, "include");
  assert.equal(upload.options.body, image);
  assert.deepEqual(upload.options.headers, {
    "Content-Type": "image/webp",
    "X-Visual-Revision": "7",
    "X-Previous-Publication-Id": "none",
  });
  assert.equal(
    download.url,
    "/api/dashboards/board/thumbnail?publicationId=pub-1",
  );
  assert.equal(download.options.cache, "no-cache");
});

test("cancelled thumbnail reads cannot report a late 401", async () => {
  const request = new AbortController();
  const session = new AbortController();
  const adapter = createApiAdapter(session.signal);
  let deliver;
  let sent;
  let expired = 0;
  const unsubscribe = subscribeToSessionExpiry(() => expired++);
  try {
    await withFetch(
      async (_url, options) => {
        sent = options;
        return new Promise((resolve) => {
          deliver = resolve;
        });
      },
      async () => {
        const image = adapter.getDashboardThumbnail("board", "pub-1", {
          signal: request.signal,
          priority: "high",
        });
        assert.equal(sent.priority, "high");
        assert.equal(sent.signal.aborted, false);
        request.abort();
        assert.equal(sent.signal.aborted, true);
        assert.equal(session.signal.aborted, false);
        deliver(jsonResponse({}, 401));
        await assert.rejects(image, { name: "AbortError" });
        assert.equal(expired, 0);
      },
    );
  } finally {
    unsubscribe();
  }
});
