// 由 scripts/generate-api-types.mjs 从 /openapi/v1.json 生成，请勿手改。
export interface paths {
    "/api/license": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/license/preview": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["LicenseActivateRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/license/activate": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["LicenseActivateRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/license/renewal-request": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["LicenseRenewalRequestBody"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/license/history": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/license/recovery": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/license/recovery/verify": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/auth/me": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["SessionUserView"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/auth/refresh": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["SessionResponse"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/auth/logout": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description No Content */
                204: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/auth/password": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["PasswordChangeRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["SessionResponse"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/auth/me/locale": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["LocaleRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/protocols": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** List protocol form metadata sourced from IProtocolSpec */
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/protocols/capabilities": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** List protocol capability levels: configurable, driver installed, online verified */
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/protocols/iec61850/scl/parse": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Parse an SCD/ICD/CID file offline and list data attributes */
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/realtime": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** 当前值快照（原始质量码与采样时间；界面按 freshness 阈值另行标记过期） */
        get: {
            parameters: {
                query?: {
                    tagIds?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["TagValue"][];
                    };
                };
                /** @description Bad Request */
                400: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/realtime/freshness": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    tagIds?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["RealtimeFreshness"][];
                    };
                };
                /** @description Bad Request */
                400: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/history": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    tagIds?: string;
                    from?: string;
                    to?: string;
                    resolution?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["HistoryRangeResponse"];
                    };
                };
                /** @description Bad Request */
                400: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Service Unavailable */
                503: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Gateway Timeout */
                504: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/history/reconcile": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** Reconcile raw samples with hourly aggregates on identical hour boundaries */
        get: {
            parameters: {
                query?: {
                    tagIds?: string;
                    from?: string;
                    to?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["HistoryReconcileReport"];
                    };
                };
                /** @description Bad Request */
                400: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/history/snapshot": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** Restore the last historical sample of each tag before a timestamp */
        get: {
            parameters: {
                query?: {
                    tagIds?: string;
                    ts?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["HistorySnapshotResponse"];
                    };
                };
                /** @description Bad Request */
                400: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/history/analysis": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    tagIds?: string;
                    from?: string;
                    to?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["HistoryAnalysisResult"];
                    };
                };
                /** @description Bad Request */
                400: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/history/drift": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    tagIds?: string;
                    from?: string;
                    to?: string;
                    baselineHours?: number | string;
                    recentHours?: number | string;
                    minSamples?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["TrendDriftReport"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/history/drift/validation": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    tagIds?: string;
                    from?: string;
                    to?: string;
                    baselineHours?: number | string;
                    recentHours?: number | string;
                    minSamples?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["TrendDriftValidationReport"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/history/quarantine": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** List quarantined history corruption records */
        get: {
            parameters: {
                query?: {
                    status?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["HistoryQuarantineList"];
                    };
                };
                /** @description Bad Request */
                400: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/history/quarantine/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** Get one quarantined history corruption record with raw content */
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: string;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["HistoryQuarantineDetail"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Not Found */
                404: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/history/quarantine/{id}/validate": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Validate manually repaired content for a quarantined history record */
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: string;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": null | components["schemas"]["HistoryQuarantineRepairRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["HistoryQuarantineValidationResult"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Not Found */
                404: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/history/quarantine/{id}/reimport": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Validate and reimport manually repaired quarantined history data */
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: string;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": null | components["schemas"]["HistoryQuarantineRepairRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["HistoryQuarantineReimportResult"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Not Found */
                404: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Conflict */
                409: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/alarm-shelves": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    history?: boolean;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/commands": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["CommandRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["CommandResultResponse"];
                    };
                };
                /** @description Bad Request */
                400: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Conflict */
                409: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Too Many Requests */
                429: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/commands/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: string;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["CommandTrackingStatus"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Not Found */
                404: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/logs": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    from?: string;
                    to?: string;
                    keyword?: string;
                    page?: number | string;
                    pageSize?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/auth/access": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/desktop/heartbeat": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["DesktopClientHeartbeat"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/desktop/clients": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["DesktopClientList"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/client-policy": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/health/live": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/health/live": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/health": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/health": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/metrics": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ha/role": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/auth/site-info": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** Get public site identity and demo display mode */
        get: operations["GetSiteInfo"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/auth/login": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["LoginRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["SessionResponse"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/auth/demo-session": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Issue a default administrator session when DemoMode is enabled */
        post: operations["CreateDemoSession"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/devices/acquisition": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/devices/{id}/acquisition": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/devices/{id}/acquisition-path": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["DeviceAcquisitionPathRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/devices/{id}/acquisition-path/auto": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/devices/{id}/bus-peers": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["DeviceBusPeerInfo"][];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/devices": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    search?: string;
                    protocol?: string;
                    enabled?: string;
                    health?: string;
                    gatewayId?: number | string;
                    skip?: number | string;
                    take?: number | string;
                    sort?: string;
                    order?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["Device"][];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["DeviceRequest"];
                };
            };
            responses: {
                /** @description Created */
                201: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["Device"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/devices/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["Device"];
                    };
                };
            };
        };
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["DeviceRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["Device"];
                    };
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description No Content */
                204: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/devices/{id}/enabled": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["DeviceEnabledRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["Device"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/devices/{id}/delete-impact": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["DeviceDeleteImpact"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/devices/{id}/test": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": null | components["schemas"]["DeviceProbeRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["DeviceProbeResult"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/devices/test-draft": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["DeviceDraftTestRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["DeviceProbeResult"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/channels": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ChannelRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/channels/{id}/diagnostics": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/channels/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ChannelRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/simulation/{deviceId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** Read the simulation snapshot of a device */
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    deviceId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/simulation/{deviceId}/force": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Force a raw value on a simulated tag */
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    deviceId: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["SimulationForceRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/simulation/{deviceId}/release": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Release one or all forced values of a simulated device */
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    deviceId: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["SimulationReleaseRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/simulation/{deviceId}/fault": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Inject or clear a simulated communication fault */
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    deviceId: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["SimulationFaultRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        /** Clear the simulated communication fault */
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    deviceId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/simulation/{deviceId}/reset": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Clear all forced values and faults of a simulated device */
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    deviceId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/assets": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    search?: string;
                    status?: components["schemas"]["AssetStatus"];
                    areaId?: number | string;
                    deviceId?: number | string;
                    enabled?: boolean;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["Asset"][];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["AssetRequest"];
                };
            };
            responses: {
                /** @description Created */
                201: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["Asset"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/assets/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["AssetRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["Asset"];
                    };
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/assets/{id}/maintenance": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["AssetMaintenanceView"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/work-orders": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    search?: string;
                    status?: components["schemas"]["WorkOrderStatus"];
                    type?: components["schemas"]["WorkOrderType"];
                    priority?: components["schemas"]["WorkOrderPriority"];
                    assetId?: number | string;
                    areaId?: number | string;
                    overdue?: boolean;
                    take?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["MaintenanceWorkOrder"][];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["WorkOrderRequest"];
                };
            };
            responses: {
                /** @description Created */
                201: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["MaintenanceWorkOrder"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/work-orders/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["WorkOrderRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["MaintenanceWorkOrder"];
                    };
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/work-orders/{id}/status": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["WorkOrderStatusRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["MaintenanceWorkOrder"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/work-orders/{id}/parts": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["SparePartMovement"][];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["WorkOrderPartRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["WorkOrderPartIssueResult"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/work-orders/{id}/review": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["WorkOrderCompletionReviewView"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/work-orders/candidates": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    status?: components["schemas"]["AlarmWorkOrderCandidateStatus"];
                    deviceId?: number | string;
                    faultCode?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["AlarmWorkOrderCandidateView"][];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["AlarmWorkOrderCandidateRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["AlarmWorkOrderCandidateBatchResult"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/work-orders/candidates/from-alarms": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["AlarmWorkOrderCandidateRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["AlarmWorkOrderCandidateBatchResult"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/work-orders/candidates/{id}/convert": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["AlarmWorkOrderCandidateConvertResult"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/work-orders/candidates/{id}/dismiss": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["AlarmWorkOrderCandidateView"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/spare-parts": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    search?: string;
                    lowStock?: boolean;
                    enabled?: boolean;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["SparePart"][];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["SparePartRequest"];
                };
            };
            responses: {
                /** @description Created */
                201: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["SparePart"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/spare-parts/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["SparePartRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["SparePart"];
                    };
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/spare-parts/{id}/movements": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["SparePartMovement"][];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["SparePartMovementRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["SparePart"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/maintenance-plans/for-asset/{assetId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    assetId: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["MaintenancePlanRequest"];
                };
            };
            responses: {
                /** @description Created */
                201: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["MaintenancePlan"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/maintenance-plans/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["MaintenancePlanRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["MaintenancePlan"];
                    };
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/maintenance-plans/{id}/order": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["GeneratedWorkOrder"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/spc/charts": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["SpcChartRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/spc/charts/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["SpcChartRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/spc/charts/{id}/samples": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    from?: number | string;
                    to?: number | string;
                    take?: number | string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/spc/charts/{id}/violations": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    from?: number | string;
                    to?: number | string;
                    activeOnly?: boolean;
                    take?: number | string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/spc/charts/{id}/reset-limits": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/spc/charts/{id}/baselines": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["SpcBaselineView"][];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/spc/charts/{id}/sample": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["SpcPieceSampleRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/quality/defect-codes": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    enabled?: boolean;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["QualityDefectCodeRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/quality/defect-codes/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["QualityDefectCodeRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/quality/inspections": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    search?: string;
                    sn?: string;
                    batchNo?: string;
                    product?: string;
                    result?: components["schemas"]["QualityResult"];
                    defectCodeId?: number | string;
                    areaId?: number | string;
                    deviceId?: number | string;
                    productId?: number | string;
                    processUnitId?: number | string;
                    dispositionStatus?: components["schemas"]["QualityDispositionStatus"];
                    from?: number | string;
                    to?: number | string;
                    page?: number | string;
                    pageSize?: number | string;
                    limit?: number | string;
                    cursor?: string;
                    includeDeleted?: boolean;
                    dispositionOpen?: boolean;
                    dispositionOverdue?: boolean;
                    allTime?: boolean;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["QualityInspectionPageResponse"];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["QualityInspectionRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/quality/inspections/trace": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    sn?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["QualitySnTraceView"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/quality/inspections/{id}/context": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["QualityInspectionContextView"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/quality/inspections/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["QualityInspectionRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: {
                    reason?: string;
                    expectedVersion?: number | string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/quality/inspections/{id}/revisions": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/quality/inspections/{id}/delete": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["QualityDeleteRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/quality/sn-trace": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    sn?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["QualitySnTraceView"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/quality/summary": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    areaId?: number | string;
                    deviceId?: number | string;
                    product?: string;
                    batchNo?: string;
                    productId?: number | string;
                    processUnitId?: number | string;
                    from?: number | string;
                    to?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["QualitySummaryView"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/quality/export": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    format?: string;
                    search?: string;
                    sn?: string;
                    batchNo?: string;
                    product?: string;
                    result?: components["schemas"]["QualityResult"];
                    defectCodeId?: number | string;
                    areaId?: number | string;
                    deviceId?: number | string;
                    productId?: number | string;
                    processUnitId?: number | string;
                    from?: number | string;
                    to?: number | string;
                    dispositionOpen?: boolean;
                    dispositionOverdue?: boolean;
                    allTime?: boolean;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
                /** @description Bad Request */
                400: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Too Many Requests */
                429: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Service Unavailable */
                503: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Gateway Timeout */
                504: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/quality/sn-match": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    sn?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["QualitySnMatchView"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/quality/inspections/{inspectionId}/disposition": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    inspectionId: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["QualityDispositionOpenRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["QualityDispositionView"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/quality/sn-bindings": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    search?: string;
                    areaId?: number | string;
                    active?: boolean;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["QualitySnBindingView"][];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["QualitySnBindingRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["QualitySnBindingView"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/quality/sn-bindings/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["QualitySnBindingRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["QualitySnBindingView"];
                    };
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": unknown;
                    };
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/quality/sn-bindings/import": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["QualitySnImportRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["QualitySnImportResult"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/quality/dispositions": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    status?: components["schemas"]["QualityDispositionStatus"];
                    areaId?: number | string;
                    owner?: string;
                    inspectionId?: number | string;
                    page?: number | string;
                    pageSize?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["QualityDispositionPageView"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/quality/dispositions/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["QualityDispositionView"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/quality/dispositions/{id}/decide": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["QualityDispositionDecideRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["QualityDispositionView"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/quality/dispositions/{id}/recheck": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["QualityRecheckRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["QualityDispositionView"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/quality/dispositions/{id}/close": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["QualityDispositionCloseRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["QualityDispositionView"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/quality/standards": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    productId?: number | string;
                    processUnitId?: number | string;
                    status?: components["schemas"]["QualityStandardStatus"];
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["QualityStandardView"][];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["QualityStandardRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["QualityStandardView"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/quality/standards/active": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query: {
                    productId: number | string;
                    processUnitId: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["QualityStandardView"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/quality/standards/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["QualityStandardView"];
                    };
                };
            };
        };
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["QualityStandardRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["QualityStandardView"];
                    };
                };
            };
        };
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/quality/standards/{id}/publish": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["QualityStandardView"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/quality/standards/{id}/retire": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["QualityStandardView"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/gateways": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["GatewayCreateRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/gateways/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["GatewayUpdateRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/gateways/{id}/devices": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/gateways/{id}/batches": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    take?: number | string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["GatewayBatchTraceInfo"][];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/gateways/{id}/impact": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["GatewayImpactInfo"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/gateways/{id}/dead-letters": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    beforeTs?: number | string;
                    beforeSequence?: number | string;
                    beforeStream?: string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/gateways/{id}/dead-letters/{streamId}/{sequence}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                    streamId: string;
                    sequence: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                    streamId: string;
                    sequence: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/gateways/{id}/dead-letters/{streamId}/{sequence}/preview": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                    streamId: string;
                    sequence: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/gateways/{id}/dead-letters/{streamId}/{sequence}/replay": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                    streamId: string;
                    sequence: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/gateways/assignments/{deviceId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    deviceId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    deviceId: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["GatewayAssignmentRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/gateways/{id}/rotate-key": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/gateways/{id}/rotate-key/cancel": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/gateways/{id}/release-session": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/gateway-agent/hello": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["GatewayHello"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/gateway-agent/configuration": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/gateway-agent/heartbeat": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["GatewayHeartbeat"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/gateway-agent/goodbye": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/gateway-agent/commands": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/gateway-agent/commands/{id}/authorize": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: string;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/gateway-agent/command-results": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["GatewayCommandReceipt"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/gateway-agent/engineering": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    active?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/gateway-agent/engineering-results": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["GatewayEngineeringReply"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/gateway-agent/telemetry": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/devices/{id}/diagnostics": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    page?: number | string;
                    pageSize?: number | string;
                    search?: string;
                    quality?: components["schemas"]["TagQuality"];
                    staleOnly?: boolean;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/devices/{id}/diagnostics/export": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/devices/{id}/diagnostics/reconnect": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/devices/{id}/opc/browse": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["OpcBrowseRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/devices/{id}/opc/browse/{cursor}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                    cursor: string;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/devices/{id}/opc/import/preview": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["OpcImportRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/devices/{id}/opc/import/{previewId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                    previewId: string;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/devices/{id}/opc/certificates": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    gatewayId?: number | string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/devices/{id}/opc/certificates/{sha256}/public": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    gatewayId?: number | string;
                };
                header?: never;
                path: {
                    id: number;
                    sha256: string;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/devices/{id}/opc/certificates/{sha256}/trust": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: {
                    gatewayId?: number | string;
                };
                header?: never;
                path: {
                    id: number;
                    sha256: string;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete: {
            parameters: {
                query?: {
                    gatewayId?: number | string;
                };
                header?: never;
                path: {
                    id: number;
                    sha256: string;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/opc/certificates": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/opc/certificates/{sha256}/public": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    sha256: string;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/opc/certificates/{sha256}/trust": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    sha256: string;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    sha256: string;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/tags": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    deviceId?: number | string;
                    search?: string;
                    ids?: string;
                    deviceIds?: string;
                    quality?: string;
                    state?: string;
                    sort?: string;
                    order?: string;
                    skip?: number | string;
                    take?: number | string;
                    includeAbnormal?: boolean;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["Tag"][];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["TagRequest"];
                };
            };
            responses: {
                /** @description Created */
                201: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["Tag"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/tags/anomaly-summary": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    groupBy?: string;
                    deviceId?: number | string;
                    search?: string;
                    ids?: string;
                    deviceIds?: string;
                    quality?: string;
                    state?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["TagAnomalySummaryItem"][];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/tags/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["Tag"];
                    };
                };
            };
        };
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["TagRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["Tag"];
                    };
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description No Content */
                204: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/tags/{id}/usage": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["TagUsageView"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/tags/{id}/rebind": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["TagRebindRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["TagRebindResult"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/tags/batch": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["TagBatchRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["TagBatchCreated"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/tags/delete-check": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["TagDeleteCheckRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["TagDeleteCheckView"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/tags/export": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    deviceId?: number | string;
                    search?: string;
                    ids?: string;
                    deviceIds?: string;
                    quality?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/tags/import/preview": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "multipart/form-data": {
                        file: components["schemas"]["IFormFile"];
                    };
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/tags/import/{previewId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    previewId: string;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ImportResult"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/tags/import": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "multipart/form-data": {
                        file: components["schemas"]["IFormFile"];
                    };
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ImportResult"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/tags/{id}/diagnostics/session": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["TagDiagnosticsSnapshot"];
                    };
                };
                /** @description Not Found */
                404: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete: {
            parameters: {
                query?: {
                    sessionId?: string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description No Content */
                204: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
                /** @description Not Found */
                404: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/tags/{id}/diagnostics": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    sessionId?: string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["TagDiagnosticsSnapshot"];
                    };
                };
                /** @description Not Found */
                404: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/tags/{id}/diagnostics/track": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["TagDiagnosticsTrackRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["TagDiagnosticsSnapshot"];
                    };
                };
                /** @description Bad Request */
                400: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["HttpValidationProblemDetails"];
                    };
                };
                /** @description Not Found */
                404: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["TagDiagnosticsSnapshot"];
                    };
                };
                /** @description Not Found */
                404: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/tags/{id}/diagnostics/export": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["TagDiagnosticsExport"];
                    };
                };
                /** @description Not Found */
                404: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/calculated-tags": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["CalculatedTagRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/calculated-tags/preview": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: {
                    id?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["CalculatedTagRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/calculated-tags/compare": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Compare old vs candidate expression outputs over historical samples and separately report abnormal input downstream impact */
        post: operations["CompareCalculatedTagHistory"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/calculated-tags/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["CalculatedTagRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query: {
                    revision: number | string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/calc-jobs/csharp/capabilities": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** Get C# script availability, execution limits, policy version and deployment authorization */
        get: operations["GetCSharpScriptCapabilities"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/calc-jobs/csharp/compile": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Compile a C# script without executing it */
        post: operations["CompileCSharpScript"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/calc-jobs/csharp/preview": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Preview a snapshot without submitting control commands or saving configuration */
        post: operations["PreviewCSharpScript"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/calc-jobs/csharp/compile-library": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Compile a script library without saving it */
        post: operations["CompileCSharpLibrary"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/calc-jobs/libraries": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ScriptLibraryInput"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/calc-jobs/libraries/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ScriptLibraryInput"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query: {
                    revision: number | string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/calc-jobs/libraries/{id}/publish": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query: {
                    revision: number | string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/calc-jobs/libraries/{id}/references": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/calc-jobs": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["CalcJobRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/calc-jobs/{id}/snapshots": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    take?: number | string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/calc-jobs/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["CalcJobRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query: {
                    revision: number | string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/calc-jobs/{id}/reset": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/calc-jobs/{id}/maintenance-done": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/calc-jobs/{id}/references": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/calc-jobs/{id}/publications": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/calc-jobs/{id}/executions": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** List recent script executions with script version, termination reason, elapsed time and error */
        get: operations["ListCalcJobExecutions"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/calc-jobs/{id}/publish": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query: {
                    revision: number | string;
                    approver?: string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/calc-jobs/{id}/rollback": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query: {
                    publicationId: number | string;
                    revision: number | string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/calc-jobs/compare": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Compare old vs candidate calculation job outputs over historical samples and separately report abnormal input downstream impact */
        post: operations["CompareCalcJobHistory"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/calc-jobs/{id}/invoke": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: {
                    argument?: number | string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/calc-jobs/{id}/acknowledge-writes": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Acknowledge physically verified unknown commands without resending their values */
        post: operations["AcknowledgeScriptWrites"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/calculations/explanations": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** List latest calculation result explanations with formula version and input details */
        get: operations["ListCalculationExplanations"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/calculations/explanations/{tagId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** Get calculation explanation including formula version, input timestamps/units/qualities/simulation and dependency chain */
        get: operations["GetCalculationExplanation"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/calculations/explanations/{tagId}/versions": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** Get retained explanation snapshots per formula version for a calculated output */
        get: operations["GetCalculationExplanationVersions"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/calc-jobs/{id}/settlements": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** List cross-midnight shift settlements with pinned timezone/calendar/formula versions */
        get: operations["ListShiftSettlements"];
        put?: never;
        /** Settle a shift with pinned timezone, factory calendar version, formula version and input window */
        post: operations["SettleShift"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/calc-jobs/settlements/{settlementId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** Get one shift settlement record */
        get: operations["GetShiftSettlement"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/calc-jobs/settlements/{settlementId}/recompute": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Recompute a shift settlement with its pinned timezone/calendar/formula version and verify consistency */
        post: operations["RecomputeShiftSettlement"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/calc-jobs/settlements/{settlementId}/compare": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Replay the pinned shift window with old vs current formula on the pinned timezone/calendar and explain difference sources */
        post: operations["CompareShiftSettlementFormula"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/serial-profiles": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["SerialProfileListResponse"];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["SerialProfileRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["SerialProfileResponse"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/serial-profiles/ports": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    exceptProfileId?: number | string;
                    exceptConfigName?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["SerialPortScanResponse"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/serial-profiles/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["SerialProfileRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["SerialProfileResponse"];
                    };
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description No Content */
                204: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/serial-profiles/{id}/references": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["SerialProfileReferencesResponse"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/report-templates": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ReportTemplateRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/report-templates/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ReportTemplateRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query: {
                    revision: number | string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/report-templates/{id}/generate": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": null | components["schemas"]["ReportGenerateRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/report-templates/{id}/generate-preview": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ReportGeneratePreview"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/report-templates/{id}/revision-preview": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": null | components["schemas"]["ReportRevisionPreviewRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ReportDiff"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/report-templates/{id}/revisions": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": null | components["schemas"]["ReportRevisionRequest"];
                };
            };
            responses: {
                /** @description Created */
                201: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ReportRevisionResult"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/report-templates/{id}/jobs": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": null | components["schemas"]["ReportJobRequest"];
                };
            };
            responses: {
                /** @description Accepted */
                202: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ReportJobView"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/report-runs": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    templateId?: number | string;
                    take?: number | string;
                    before?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/report-runs/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/report-runs/{id}/download": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    format?: string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/report-runs/{id}/revision-preview": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    reason?: string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ReportDiff"];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": null | components["schemas"]["ReportRevisionPreviewRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ReportDiff"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/report-runs/{id}/revisions": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": null | components["schemas"]["ReportRevisionRequest"];
                };
            };
            responses: {
                /** @description Created */
                201: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ReportRevisionResult"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/report-runs/{id}/diff": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    baseId?: number | string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ReportDiff"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/report-runs/{id}/revision-jobs": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": null | components["schemas"]["ReportRunRevisionJobRequest"];
                };
            };
            responses: {
                /** @description Accepted */
                202: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ReportJobView"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/report-runs/{id}/verify": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/report-runs/{id}/signature": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    format?: string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/report-runs/{id}/verify-file": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: {
                    format?: string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/report-runs/{id}/approvals": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ReportSignRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/report-jobs": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    templateId?: number | string;
                    status?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ReportJobView"][];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ReportJobRequest"];
                };
            };
            responses: {
                /** @description Accepted */
                202: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ReportJobView"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/report-jobs/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ReportJobView"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/report-jobs/{id}/cancel": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ReportJobView"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/report-jobs/{id}/retry": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ReportJobView"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/project/export": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/project/import/preview": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ProjectImportRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/project/import": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ProjectImportRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/project/versions": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    page?: number | string;
                    pageSize?: number | string;
                    version?: number | string;
                    note?: string;
                    createdBy?: string;
                    fromTs?: number | string;
                    toTs?: number | string;
                    kind?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ProjectSnapshotRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/project/versions/{id}/download": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/project/diff": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query: {
                    from: string;
                    to: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/project/versions/{id}/rollback/preview": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/project/versions/{id}/rollback": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ProjectRollbackRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/project/versions/{id}/publish": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ProjectPublishInfo"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/industry-packs": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": unknown;
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/industry-packs/preview": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["IndustryPackRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": unknown;
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/industry-packs/install": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["IndustryPackRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": unknown;
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/alarm-rules": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    tagId?: number | string;
                    search?: string;
                    state?: string;
                    category?: string;
                    skip?: number | string;
                    take?: number | string;
                    sort?: string;
                    order?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["AlarmRule"][];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["AlarmRuleRequest"];
                };
            };
            responses: {
                /** @description Created */
                201: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["AlarmRule"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/alarm-rules/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["AlarmRuleRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["AlarmRule"];
                    };
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description No Content */
                204: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/alarm-rules/{id}/out-of-service": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["AlarmOutOfServiceRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["AlarmRule"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/alarm-rules/{id}/shelve": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["AlarmShelveRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["AlarmShelve"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/alarm-rules/{id}/unshelve": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": null | components["schemas"]["AlarmUnshelveRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/alarm-rules/export": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    format?: string;
                    tagId?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/alarm-rules/import/preview": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "multipart/form-data": {
                        file: components["schemas"]["IFormFile"];
                    };
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/alarm-rules/import/{previewId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    previewId: string;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["AlarmRuleImportResult"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/alarm-rules/import": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "multipart/form-data": {
                        file: components["schemas"]["IFormFile"];
                    };
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["AlarmRuleImportResult"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/alarm-rules/{id}/simulate": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["AlarmRuleSimulateRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/alarms": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** Query visible live or historical alarms */
        get: {
            parameters: {
                query?: {
                    from?: string;
                    to?: string;
                    activeOnly?: boolean;
                    live?: boolean;
                    unackedOnly?: boolean;
                    includeShelved?: boolean;
                    priorityFirst?: boolean;
                    limit?: number | string;
                    tagIds?: string;
                    touch?: boolean;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": unknown[];
                    };
                };
                /** @description Bad Request */
                400: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Too Many Requests */
                429: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/alarms/page": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /**
         * Query a filtered live or historical alarm page
         * @description Applies state, level, category, keyword, tag and area visibility before counting and paging. Live queries include active and recently returned unacknowledged alarms, ordered by severity then newest first unless priorityFirst=false. Historical queries use newest first.
         */
        get: {
            parameters: {
                query?: {
                    from?: string;
                    to?: string;
                    live?: boolean;
                    priorityFirst?: boolean;
                    state?: string;
                    level?: components["schemas"]["AlarmLevel"];
                    category?: components["schemas"]["AlarmCategory"];
                    simulated?: boolean;
                    keyword?: string;
                    tagId?: number | string;
                    tagIds?: string;
                    offset?: number | string;
                    limit?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["AlarmPageResponse"];
                    };
                };
                /** @description Bad Request */
                400: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Too Many Requests */
                429: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/alarms/{id}/timeline": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/alarms/{id}/ack": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/alarms/{id}/notes": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["AlarmNoteRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/alarms/summary": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/alarms/incidents": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    from?: string;
                    to?: string;
                    windowMinutes?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["AlarmIncidentReport"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/alarms/kpi": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    from?: string;
                    to?: string;
                    top?: number | string;
                    standingHours?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/handover/checklist": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    areaId?: number | string;
                    fromTs?: number | string;
                    cutoffTs?: number | string;
                    handoverBy?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["HandoverChecklist"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/handover/records": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    take?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["HandoverRecordView"][];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/handover/records/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["HandoverRecordView"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/handover/state": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["HandoverStateView"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/handover/drafts": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["HandoverDraftRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["HandoverRecordView"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/handover/{id}/submit": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["HandoverSubmitRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["HandoverRecordView"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/handover/{id}/accept": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["HandoverAcceptRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["HandoverRecordView"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/handover/follow-ups": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["HandoverFollowUpRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["HandoverFollowUpView"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/handover/follow-ups/{id}/close": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["HandoverFollowUpCloseRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["HandoverFollowUpView"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/handover/drafts/from-diagnosis": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["HandoverDiagnosisDraftRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["HandoverRecordView"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/project-acceptance/runs": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ProjectAcceptanceReport"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/project-acceptance/reports/{id}/recheck": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: string;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": null | components["schemas"]["ProjectAcceptanceRecheckRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ProjectAcceptanceReport"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/project-acceptance/reports": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    limit?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ProjectAcceptanceReportSummary"][];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/project-acceptance/reports/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: string;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ProjectAcceptanceReport"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/project-acceptance/compare": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    from?: string;
                    to?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ProjectAcceptanceComparison"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/project-acceptance/reports/{id}/export": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    format?: string;
                };
                header?: never;
                path: {
                    id: string;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/pdf": string;
                        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet": string;
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/project-acceptance/write-tests": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    limit?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ProjectAcceptanceWriteTestReport"][];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ProjectAcceptanceWriteTestRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ProjectAcceptanceWriteTestReport"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/alarm-analytics": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    from?: string;
                    to?: string;
                    areaId?: number | string;
                    levels?: string;
                    rules?: string;
                    categories?: string;
                    top?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/alarm-analytics/trend": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    from?: string;
                    to?: string;
                    areaId?: number | string;
                    levels?: string;
                    rules?: string;
                    categories?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/alarm-analytics/events": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    from?: string;
                    to?: string;
                    areaId?: number | string;
                    levels?: string;
                    rules?: string;
                    categories?: string;
                    source?: string;
                    kind?: string;
                    ids?: string;
                    limit?: number | string;
                    includeSimulated?: boolean;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/alarm-analytics/review": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    from?: string;
                    to?: string;
                    areaId?: number | string;
                    levels?: string;
                    rules?: string;
                    categories?: string;
                    gapMinutes?: number | string;
                    bucketMinutes?: number | string;
                    includeSimulated?: boolean;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["AlarmReviewResult"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/alarm-analytics/verify": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    ruleId?: number | string;
                    beforeFrom?: string;
                    beforeTo?: string;
                    afterFrom?: string;
                    afterTo?: string;
                    areaId?: number | string;
                    levels?: string;
                    rules?: string;
                    categories?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["AlarmVerifyResponse"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/alarm-analytics/export": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    format?: string;
                    from?: string;
                    to?: string;
                    areaId?: number | string;
                    levels?: string;
                    rules?: string;
                    categories?: string;
                    top?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
                /** @description Bad Request */
                400: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Too Many Requests */
                429: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Service Unavailable */
                503: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Gateway Timeout */
                504: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/alarm-analytics/thresholds": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["AlarmThresholdsRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/alarm-analytics/rollups": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/alarm-analytics/rollups/rebuild": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["AlarmRollupRebuildRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/annunciators": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["AnnunciatorPanelInput"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/annunciators/status": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/annunciators/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["AnnunciatorPanelInput"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/annunciators/{id}/silence": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": null | components["schemas"]["SilenceRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/annunciators/{id}/clear-silence": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/annunciators/{id}/test": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/annunciators/ack-visible": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": null | components["schemas"]["AckVisibleRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/annunciators/silence-visible": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": null | components["schemas"]["SilenceRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/oee/lines": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ProductionLineRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/oee/lines/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ProductionLineRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/oee/products": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ProductionProductRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/oee/products/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ProductionProductRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/oee/shifts": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ProductionShiftRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/oee/shifts/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ProductionShiftRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/oee/reasons": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["DowntimeReasonRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/oee/reasons/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["DowntimeReasonRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/oee/downtimes": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    from?: number | string;
                    to?: number | string;
                    lineId?: number | string;
                    confirmed?: boolean;
                    ongoing?: boolean;
                    unassigned?: boolean;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["DowntimeEventRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/oee/downtimes/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["DowntimeEventRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/oee/downtimes/{id}/confirm": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": null | components["schemas"]["DowntimeConfirmRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/oee/downtimes/import-alarms": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: {
                    from?: number | string;
                    to?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/oee/corrections": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    from?: number | string;
                    to?: number | string;
                    lineId?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["CountCorrectionView"][];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["CountCorrectionRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/oee/counters/reset": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["CounterResetRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/oee/counters/events": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    from?: number | string;
                    to?: number | string;
                    lineId?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["CounterEventView"][];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/oee/analytics": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    from?: string;
                    to?: string;
                    areaId?: number | string;
                    lineId?: number | string;
                    productId?: number | string;
                    shiftId?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/oee/export": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    format?: string;
                    from?: string;
                    to?: string;
                    areaId?: number | string;
                    lineId?: number | string;
                    productId?: number | string;
                    shiftId?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
                /** @description Bad Request */
                400: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Too Many Requests */
                429: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Service Unavailable */
                503: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Gateway Timeout */
                504: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/oee/shift-timezone": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ShiftTimeZoneRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/oee/thresholds": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["OeeThresholdsRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/oee/rollups": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/oee/rollups/rebuild": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["OeeRollupRebuildRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/notification-outbox/failed": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    includeAcknowledged?: boolean;
                    before?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/notification-outbox/acknowledge": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["OutboxAcknowledgeRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/notification-outbox/retry": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["OutboxRetryRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/notification-outbox/recent": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    take?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/notification-outbox/{id}/confirm": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: {
                content: {
                    "application/json": null | components["schemas"]["OutboxConfirmRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/notification-channels": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["NotificationChannelView"][];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["NotificationChannelRequest"];
                };
            };
            responses: {
                /** @description Created */
                201: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["NotificationChannelView"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/notification-channels/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["NotificationChannelRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["NotificationChannelView"];
                    };
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/notification-channels/{id}/test": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ChannelTestRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/duty-shifts": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["DutyShift"][];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["DutyShiftRequest"];
                };
            };
            responses: {
                /** @description Created */
                201: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["DutyShift"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/duty-shifts/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["DutyShiftRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["DutyShift"];
                    };
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/notification-routes": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["NotificationRoute"][];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["NotificationRouteRequest"];
                };
            };
            responses: {
                /** @description Created */
                201: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["NotificationRoute"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/notification-routes/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["NotificationRouteRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["NotificationRoute"];
                    };
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/control/check": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ControlCheckRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ControlCheck"];
                    };
                };
                /** @description Bad Request */
                400: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Not Found */
                404: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/control/check-text": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ControlTextCheckRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ControlCheck"];
                    };
                };
                /** @description Bad Request */
                400: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Not Found */
                404: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/control/points": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/control/points/{tagId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    tagId: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ControlPointRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    tagId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/control/modes": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/control/modes/{deviceId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    deviceId: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["DeviceModeRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/control/lockouts": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    all?: boolean;
                    before?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["LockoutRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/control/lockouts/{id}/remove": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ReasonRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/control/requests": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    status?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/control/requests/{id}/approve": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: string;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["DecisionRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/control/requests/{id}/reject": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: string;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["DecisionRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/control/sequences": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["SequenceRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/control/sequences/validate": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["SequenceRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/control/sequences/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["SequenceRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/control/sequences/{id}/check-start": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/control/sequences/{id}/start": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["SequenceStartRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/control/runs": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    sequenceId?: number | string;
                    before?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/control/runs/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/control/runs/{id}/abort": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/control/runs/{id}/field-check": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["FieldCheckRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["FieldCheckResponse"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/control/audit": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    from?: string;
                    to?: string;
                    areaId?: number | string;
                    category?: string;
                    keyword?: string;
                    page?: number | string;
                    pageSize?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ControlAuditPage"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/control/external-writes": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    take?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/control/momentary-leases": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/process-units": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    areaId?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ProcessUnitView"][];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ProcessUnitRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ProcessUnitView"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/process-units/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ProcessUnitRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ProcessUnitView"];
                    };
                };
                /** @description Conflict */
                409: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/recipes/templates": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["RecipeTemplateRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/recipes/templates/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["RecipeTemplateRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/recipes": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    templateId?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["RecipeRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/recipes/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["RecipeRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/recipes/{id}/versions": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/recipes/{id}/versions/{version}/publish": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                    version: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": Record<string, never>;
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/recipes/{id}/retire": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": Record<string, never>;
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/recipes/{id}/versions/{version}/restore": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                    version: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": Record<string, never>;
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/recipes/compare": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query: {
                    left: number | string;
                    leftVersion?: number | string;
                    right: string;
                    rightVersion?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/recipes/upload": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["RecipeUploadRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/recipes/{id}/check": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["RecipeDownloadRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/recipes/{id}/download": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["RecipeDownloadRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/recipes/downloads": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    recipeId?: number | string;
                    before?: number | string;
                    attentionOnly?: boolean;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/recipes/downloads/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": Record<string, never>;
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/recipes/downloads/{id}/verify": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["RecipeVerifyRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": Record<string, never>;
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/recipes/downloads/{id}/recheck": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": Record<string, never>;
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/recipes/downloads/{id}/abort": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": Record<string, never>;
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/production-batches": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    batchNumber?: string;
                    recipeId?: number | string;
                    recipeVersion?: number | string;
                    before?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ProductionBatchStartRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/production-batches/reviews": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    kind?: string;
                    includeResolved?: boolean;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/production-batches/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/production-batches/check": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ProductionBatchCheckRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/production-batches/{id}/abort": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/production-batches/{id}/review": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ProductionBatchReviewRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/production-batches/{id}/quantities": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ProductionBatchQuantitiesRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/production-batches/{id}/reconcile-quantities": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ProductionBatchQuantitiesRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/production-batches/{id}/restore-recipe": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/traceability/jobs": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["TraceabilityJobResponse"][];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["TraceabilityJobRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/traceability/pending-scans": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["TraceabilityPendingScanResponse"][];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/traceability/jobs/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["TraceabilityJobRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/traceability/jobs/{id}/scan": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["TraceabilityScanRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/traceability/records": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** Query permitted captures by SN, time, job and saved inspection outcome. Use the opaque cursor for stable paging. */
        get: operations["GetTraceabilityRecords"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/traceability/attempts": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** Query failed capture attempts and PLC-pending attempts without a stored record. Use the opaque cursor for stable paging. */
        get: operations["GetTraceabilityAttempts"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/traceability/jobs/{id}/versions": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["TraceabilityJobVersionResponse"][];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/traceability/sn/{sn}/history": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** Build a product history for one SN from captures, failures, inspections and dispositions. */
        get: operations["GetTraceabilityHistory"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/traceability/manual-records": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** Query manual traceability records, which never overwrite automatic captures. Use the opaque cursor for stable paging. */
        get: operations["GetTraceabilityManualRecords"];
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["TraceabilityManualRecordRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["TraceabilityManualRecordResponse"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/reports": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    type?: string;
                    from?: string;
                    to?: string;
                    tagIds?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ReportResult"];
                    };
                };
                /** @description Bad Request */
                400: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Too Many Requests */
                429: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Service Unavailable */
                503: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Gateway Timeout */
                504: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/reports/export": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    type?: string;
                    from?: string;
                    to?: string;
                    tagIds?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
                /** @description Bad Request */
                400: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Too Many Requests */
                429: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Service Unavailable */
                503: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Gateway Timeout */
                504: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/audit-dead-letters": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** List quarantined corrupt audit records (system administrators only) */
        get: operations["ListAuditDeadLetters"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/audit-dead-letters/{id}/replay": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Repair and replay one quarantined audit record with the original outbox row as idempotency key */
        post: operations["ReplayAuditDeadLetter"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/users": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["UserCreateRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/users/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["UserUpdateRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/users/{id}/password": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["PasswordResetRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/areas": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["AreaRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/areas/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["AreaRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/roles": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["AccessRoleRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/roles/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["AccessRoleRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/users/{id}/assignments": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["AssignmentsRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/screens": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    draft?: boolean;
                    refs?: boolean;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ScreenCreateRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/screens/tag-index": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ScreenTagIndexEntry"][];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/screens/search-index": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    draft?: boolean;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ScreenSearchTermRow"][];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/screens/folders": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    areaId?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ScreenFolderView"][];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ScreenFolderRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ScreenFolderView"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/screens/folders/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ScreenFolderRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ScreenFolderView"];
                    };
                };
                /** @description Conflict */
                409: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/screens/{id}/folder": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ScreenFolderMoveRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/screens/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    draft?: boolean;
                    asOf?: number | string;
                    revision?: number | string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ScreenSaveRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query: {
                    revision: number | string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/screens/{id}/thumbnail": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    draft?: boolean;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/screens/validate": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: {
                    screenId?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ScreenDocument"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/screens/{id}/versions": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    limit?: number | string;
                    beforeRevision?: number | string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/screens/{id}/versions/{revision}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                    revision: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/screens/{id}/usage": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/screens/{id}/publish": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ScreenRevisionRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/screens/{id}/rollback": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ScreenRollbackRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/screens/{id}/runtime-report": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ScreenRuntimeReportRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/screens/{id}/actions/{nodeId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                    nodeId: string;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ScreenCommandRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/hmi/library": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["HmiLibraryRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/hmi/library/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["HmiLibraryRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/hmi/library/import": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["HmiLibraryRequest"][];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/hmi/library/{id}/versions": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": unknown;
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/hmi/library/{id}/versions/{version}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                    version: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": unknown;
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/hmi/library/{id}/upgrade-impact": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    version?: number | string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["HmiLibraryUpgradeImpact"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/hmi/library/{id}/upgrade-preview/{screenId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    version?: number | string;
                };
                header?: never;
                path: {
                    id: number;
                    screenId: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["HmiLibraryUpgradePreview"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/hmi/library/{id}/publish": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["HmiLibraryPublishRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": unknown;
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/hmi/library/{id}/versions/{version}/restore": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                    version: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["HmiLibraryRestoreRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": unknown;
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/hmi/layouts": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    draft?: boolean;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["HmiLayoutRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/hmi/layouts/published-meta": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["HmiLayoutMetaView"][];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/hmi/layouts/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    draft?: boolean;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["HmiLayoutRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: {
                    revision?: number | string;
                    expectedWorkstationIds?: string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/hmi/layouts/{id}/publish": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["HmiLayoutPublishRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": unknown;
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/hmi/layouts/{id}/rollback": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["HmiLayoutRollbackRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": unknown;
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/hmi/layouts/{id}/versions": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    limit?: number | string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": unknown;
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/hmi/layouts/{id}/versions/{revision}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                    revision: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": unknown;
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/hmi/layouts/{id}/manifest": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    targetRevision?: number | string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["HmiLayoutManifest"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/hmi/layouts/{id}/delete-impact": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["HmiLayoutDeleteImpactView"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/hmi/workstations": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["HmiWorkstationRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/hmi/workstations/resolve": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    name?: string;
                    id?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/hmi/workstations/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["HmiWorkstationRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: {
                    updatedTs?: number | string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/hmi/workstations/{id}/monitor-map": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["HmiMonitorMapping"][];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/hmi/workstations/{id}/heartbeat": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": unknown;
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/kiosk-playlists": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["KioskPlaylistRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/kiosk-playlists/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["KioskPlaylistRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query?: {
                    revision?: number | string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/kiosk-playlists/{id}/enter-monitor": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/kiosk-playlists/leave-monitor": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/kiosk-playlists/{id}/duty": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["KioskDutyRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["KioskDutyView"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/kiosk-playlists/{id}/duty/{dutyId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                    dutyId: string;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["KioskDutyHeartbeatRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["KioskDutyView"];
                    };
                };
            };
        };
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/kiosk-playlists/{id}/duty/{dutyId}/end": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                    dutyId: string;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["KioskDutyEndView"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/kiosk-playlists/{id}/confirm": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["KioskPlaylistAckRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["KioskPlaylistAckView"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/kiosk-playlists/{id}/ack": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["KioskPlaylistAckRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["KioskPlaylistAckView"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/kiosk-playlists/{id}/confirmations": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    limit?: number | string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["KioskConfirmationView"][];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/kiosk-playlists/{id}/dwells": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    limit?: number | string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["KioskDwellView"][];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["KioskDwellBatchRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["KioskDwellReportResult"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/kiosk-playlists/{id}/displays": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["KioskDisplayView"][];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/object-templates/examples/pump": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/object-templates/examples/test-bench": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/object-templates": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ObjectTemplateSaveRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/object-templates/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ObjectTemplateSaveRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        post?: never;
        delete: {
            parameters: {
                query: {
                    revision: number | string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/object-templates/{id}/versions/{version}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                    version: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/object-templates/validate": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ObjectTemplateDocument"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/object-templates/{id}/publish": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ObjectTemplatePublishRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/object-templates/{id}/instantiate/preview": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ObjectBatchRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/object-templates/{id}/instantiate": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ObjectBatchRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/object-templates/{id}/bind-device/preview": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ObjectBindDeviceRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": unknown;
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/object-templates/{id}/bind-device": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ObjectBindDeviceRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": unknown;
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/object-instances": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    templateId?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/object-instances/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete: {
            parameters: {
                query: {
                    revision: number | string;
                };
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/object-instances/{id}/upgrade/preview": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ObjectUpgradeRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/object-instances/upgrade": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ObjectUpgradeBatchRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/health": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** 健康检查 */
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ExternalHealthView"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Too Many Requests */
                429: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/tags": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** 列出可见测点 */
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ExternalTagView"][];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Too Many Requests */
                429: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/tags/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** 获取单个测点 */
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ExternalTagView"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Not Found */
                404: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
                /** @description Too Many Requests */
                429: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/realtime": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** 当前值（查询参数；过期值质量降级为 Bad 并标记 stale） */
        get: {
            parameters: {
                query?: {
                    tagIds?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ExternalValueView"][];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Too Many Requests */
                429: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/realtime/batch": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** 当前值（批量；过期值质量降级为 Bad 并标记 stale） */
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["RealtimeBatchRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ExternalValueView"][];
                    };
                };
                /** @description Bad Request */
                400: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Too Many Requests */
                429: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/history": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** 历史查询 */
        get: {
            parameters: {
                query?: {
                    tagIds?: string;
                    from?: string;
                    to?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ExternalHistoryView"];
                    };
                };
                /** @description Bad Request */
                400: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Too Many Requests */
                429: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Service Unavailable */
                503: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Gateway Timeout */
                504: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/alarms": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** 报警列表 */
        get: {
            parameters: {
                query?: {
                    from?: string;
                    to?: string;
                    activeOnly?: boolean;
                    limit?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": unknown[];
                    };
                };
                /** @description Bad Request */
                400: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Too Many Requests */
                429: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/commands": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** 下发控制（走现场控制闭环；不可写测点返回 success=false 与 refusals） */
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["ExternalCommandRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["ExternalCommandView"];
                    };
                };
                /** @description Bad Request */
                400: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Conflict */
                409: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Too Many Requests */
                429: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/external/status": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/external/keys": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["CreateKeyRequest"];
                };
            };
            responses: {
                /** @description Bad Request */
                400: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/external/keys/{id}/revoke": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Not Found */
                404: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/external/keys/{id}/enabled": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: number;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["EnableKeyRequest"];
                };
            };
            responses: {
                /** @description Bad Request */
                400: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Forbidden */
                403: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
                /** @description Not Found */
                404: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/problem+json": components["schemas"]["ProblemDetails"];
                    };
                };
            };
        };
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ai/tools": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /**
         * 列出可供大模型调用的只读工具定义
         * @description Returns OpenAI-style function definitions for every read-only endpoint in this group. Use them directly as Function Calling tools.
         */
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ai/devices": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /**
         * 查询设备状态列表
         * @description Lists configured devices with cached collector status (online, last poll time, cycle time, communication failures). Devices outside the caller's areas are omitted entirely. A null online value means no collector status is available, not that the device is offline.
         */
        get: {
            parameters: {
                query?: {
                    areaId?: number | string;
                    online?: boolean;
                    keyword?: string;
                    limit?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["AiDevicesResponse"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ai/realtime": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /**
         * 读取测点当前值
         * @description Reads cached current values for up to 200 tags selected by tagIds, names or deviceId. Returns quality and timestamps. Tags without a cached value are listed in missingTagIds and must not be read as zero. Never triggers device I/O.
         */
        get: {
            parameters: {
                query?: {
                    tagIds?: string;
                    names?: string;
                    deviceId?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["AiRealtimeResponse"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ai/trends": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /**
         * 查询历史趋势
         * @description Queries history for 1 to 10 tags over a bounded window (default 24 hours, max 31 days). Returns possibly downsampled series with Unix millisecond timestamps and a dataAsOf marker. Exceeding the history concurrency or read budget returns HTTP 429.
         */
        get: {
            parameters: {
                query?: {
                    tagIds?: string;
                    names?: string;
                    from?: string;
                    to?: string;
                    maxPoints?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["AiTrendsResponse"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ai/alarms": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /**
         * 查询报警历史
         * @description Queries alarm history over a bounded window (default last 7 days) with optional state, level, keyword and tag filters. Only alarms in the caller's areas are returned. Read-only: no acknowledgement, shelving or suppression is performed.
         */
        get: {
            parameters: {
                query?: {
                    from?: string;
                    to?: string;
                    state?: string;
                    level?: string;
                    keyword?: string;
                    tagId?: number | string;
                    offset?: number | string;
                    limit?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["AiAlarmsResponse"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ai/reports": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /**
         * 生成统计报表
         * @description Builds a daily or monthly aggregate report (avg/min/max/count) for up to 50 tags. Returns the computed series as JSON; no file is written and nothing is emailed.
         */
        get: {
            parameters: {
                query?: {
                    type?: string;
                    from?: string;
                    to?: string;
                    tagIds?: string;
                    names?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["AiReportsResponse"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ai/tags": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /**
         * 检索测点目录
         * @description Lists tags visible to the caller with name, device, unit and writability. Use this to resolve tag IDs before calling realtime, trends or reports.
         */
        get: {
            parameters: {
                query?: {
                    keyword?: string;
                    deviceId?: number | string;
                    areaId?: number | string;
                    limit?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["AiTagsResponse"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ai/field/shift-downtime": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /**
         * 本班最久停机诊断
         * @description Answers “本班最久停机” for the caller's visible production lines: finds the enabled shift window containing `at` (default now), ranks confirmed downtime events clipped to [shift start, at], and returns time range, devices, raw record links, quality/gaps, a verified event sequence and check candidates (never conclusions). Unconfirmed candidates and missing reasons are listed as gaps, not fabricated. Cross-area lineId/areaId/shiftId returns 403. Read-only.
         */
        get: operations["aiFieldShiftDowntime"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ai/field/alarm-context": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /**
         * 报警发生前后 N 分钟现场上下文
         * @description Explains what happened around one alarm. Window = [start − N min, max(end, start) + N min] (default N=5, 1..30), truncated to min(now, start + N min) while the alarm is still active. Returns lifecycle/related-alarm/quality-change events as a verified sequence, history signals with quality stats, missing/bad-quality intervals from the history gap finder, alarm monitoring gaps, raw record links, and rule Cause/Action text only as check candidates. Cross-area alarm returns 403. Read-only.
         */
        get: operations["aiFieldAlarmContext"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ai/field/sn-ng": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /**
         * 这个 SN 为什么判 NG
         * @description Explains why a serial number was judged NG. Looks back 30 days by default (bounded by the AI max range): returns the latest Failed capture (or manual record) with field-level outcomes (value vs PassValue/FailValue), nonconforming quality inspection items with measured value vs tolerances, failed attempts and scan events as a verified timeline, explicit data gaps (no record, outcome without failed field, bad quality, simulated, partial area visibility) and check candidates. Returns 403 when records exist only outside the caller's areas. Never fabricates a root cause. Read-only.
         */
        get: operations["aiFieldSnNg"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/system-health/overview": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** Unified runtime health overview with per-module sampling times and isolated timeouts */
        get: operations["GetSystemHealthOverview"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/system-health/export": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** Export a diagnostic health report; sensitive configuration stays redacted for non-system users */
        get: operations["ExportSystemHealthReport"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/maintenance/backups": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/maintenance/backups/run": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/maintenance/backups/runs": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/maintenance/backups/targets": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/maintenance/backups/security": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/maintenance/backups/{fileName}/drill": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    fileName: string;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/maintenance/backups/{fileName}/verify": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    fileName: string;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/maintenance/backups/{fileName}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    fileName: string;
                };
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/maintenance/diagnostics": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/maintenance/aggregates/rebuild": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["AggregateRebuildRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ha/status": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["HaStatus"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ha/preflight": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["HaPreflightReport"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ha/takeover-review/commands/{id}/verify": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path: {
                    id: string;
                };
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["HaVerifyCommandRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["HaVerifyCommandResponse"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ha/switchover": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["HaActionRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ha/promote": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["HaActionRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ha/trust-sessions": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["HaActionRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ha/peer/status": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ha/peer/manifest": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ha/peer/runtime": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ha/peer/config": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ha/peer/history": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query: {
                    file: string;
                    table: string;
                    after: number | string;
                    limit?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ha/peer/runtime-changes": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query: {
                    after: number | string;
                    limit?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ha/peer/secrets": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ha/peer/spool": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ha/peer/history-loss": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ha/peer/handover": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["HaHandoverRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ha/peer/switchover": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["HaForwardRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
}
export type webhooks = Record<string, never>;
export interface components {
    schemas: {
        AccessAreaView: {
            /** Format: int32 */
            areaId: number | string;
            permissions: string[];
        };
        AccessMatrixCellView: {
            resource: string;
            action: string;
            permission: string;
            scope: string;
        };
        AccessRoleRequest: {
            name: string;
            description: null | string;
            permissions: string[];
        };
        AccessView: {
            global: string[];
            areas: components["schemas"]["AccessAreaView"][];
            matrix: components["schemas"]["AccessMatrixCellView"][];
        };
        /**
         * @default Pulse
         * @enum {unknown}
         */
        AccumulatorMode: "Pulse" | "Flow";
        AckVisibleRequest: {
            note: null | string;
            /** Format: int32 */
            limit: null | number | string;
        };
        /** @enum {unknown} */
        AcquisitionPathKind: "Primary" | "Standby" | null;
        AggregateRebuildRequest: {
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
        };
        AiAlarmContextAnswer: {
            diagnosis: string;
            question: string;
            /** Format: int64 */
            dataAsOf: number | string;
            timeRange: components["schemas"]["AiDiagnosisTimeRange"];
            answer: components["schemas"]["AiAlarmContextConclusion"];
            devices: components["schemas"]["AiDiagnosisDevice"][];
            relatedAlarms: components["schemas"]["AiAlarmContextItem"][];
            signals: components["schemas"]["AiAlarmContextSignal"][];
            verifiedSequence: components["schemas"]["AiDiagnosisEvent"][];
            checkCandidates: components["schemas"]["AiDiagnosisCheckCandidate"][];
            quality: components["schemas"]["AiDiagnosisQuality"];
            gaps: components["schemas"]["AiDiagnosisGap"][];
            links: components["schemas"]["AiDiagnosisLinks"];
            hasAnswer?: boolean;
            summary?: null | string;
        };
        AiAlarmContextConclusion: {
            hasAnswer: boolean;
            summary: string;
            alarm: components["schemas"]["AiAlarmContextItem"];
            /** Format: int64 */
            windowMinutes: number | string;
        };
        AiAlarmContextItem: {
            /** Format: int32 */
            id: number | string;
            isPrimary: boolean;
            /** Format: int32 */
            tagId: null | number | string;
            tagName: null | string;
            /** Format: int32 */
            deviceId: null | number | string;
            deviceName: null | string;
            message: string;
            level: string;
            state: string;
            /** Format: double */
            value: number | string;
            /** Format: int64 */
            startTs: number | string;
            /** Format: int64 */
            endTs: null | number | string;
            /** Format: int64 */
            ackTs: null | number | string;
            ackUser: null | string;
            endReason: null | string;
            shelved: boolean;
            suppressed: boolean;
            simulated: boolean;
            /** Format: int32 */
            ruleId: null | number | string;
            cause: null | string;
            action: null | string;
            uiPath: string;
            apiPath: string;
        };
        AiAlarmContextSignal: {
            /** Format: int32 */
            tagId: number | string;
            name: string;
            unit: null | string;
            isPrimary: boolean;
            /** Format: int32 */
            samples: number | string;
            /** Format: int32 */
            goodSamples: number | string;
            /** Format: int32 */
            badSamples: number | string;
            /** Format: int32 */
            simulatedSamples: number | string;
            /** Format: int64 */
            firstTs: null | number | string;
            /** Format: int64 */
            lastTs: null | number | string;
            /** Format: double */
            min: null | number | string;
            /** Format: double */
            max: null | number | string;
            /** Format: double */
            firstValue: null | number | string;
            /** Format: double */
            lastValue: null | number | string;
            hasData: boolean;
            qualityGaps: components["schemas"]["AiDiagnosisGap"][];
            uiPath: string;
            apiPath: string;
        };
        AiAlarmsResponse: {
            items: unknown[];
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            offset: number | string;
            /** Format: int32 */
            limit: number | string;
            /** Format: int64 */
            dataAsOf: number | string;
        };
        AiDeviceItem: {
            /** Format: int32 */
            id: number | string;
            name: string;
            /** Format: int32 */
            areaId: number | string;
            areaName: null | string;
            enabled: boolean;
            protocol: null | string;
            address: null | string;
            description: null | string;
            online: null | boolean;
            /** Format: int64 */
            lastPollTs: null | number | string;
            /** Format: double */
            lastCycleMs: null | number | string;
            /** Format: int32 */
            tagCount: null | number | string;
            /** Format: int64 */
            commFailures: null | number | string;
            /** Format: int32 */
            reconnectAttempts: null | number | string;
            error: null | string;
            hasStatus: boolean;
        };
        AiDevicesResponse: {
            items: components["schemas"]["AiDeviceItem"][];
            /** Format: int32 */
            count: number | string;
            /** Format: int64 */
            dataAsOf: number | string;
        };
        AiDiagnosisCheckCandidate: {
            topic: string;
            reason: string;
            basis: string;
            link?: null | string;
            recordType?: null | string;
            recordId?: null | string;
        };
        AiDiagnosisDevice: {
            /** Format: int32 */
            id: null | number | string;
            name: string;
            /** Format: int32 */
            areaId: null | number | string;
            areaName: null | string;
            role: string;
            online?: null | boolean;
            /** Format: int64 */
            lastPollTs?: null | number | string;
            error?: null | string;
        };
        AiDiagnosisDraftLink: {
            method: string;
            path: string;
            body: Record<string, never>;
        };
        AiDiagnosisEvent: {
            /** Format: int64 */
            ts: number | string;
            kind: string;
            title: string;
            detail?: null | string;
            recordType?: null | string;
            recordId?: null | string;
            link?: null | string;
        };
        AiDiagnosisGap: {
            kind: string;
            detail: string;
            /** Format: int64 */
            from?: null | number | string;
            /** Format: int64 */
            to?: null | number | string;
            /** Format: int32 */
            tagId?: null | number | string;
            /** Format: int32 */
            lineId?: null | number | string;
            /** Format: int64 */
            eventId?: null | number | string;
        };
        AiDiagnosisLinks: {
            rawRecords: components["schemas"]["AiDiagnosisRawLink"][];
            report: null | components["schemas"]["AiDiagnosisReportLink"];
            handoverDraft: components["schemas"]["AiDiagnosisDraftLink"];
        };
        AiDiagnosisQuality: {
            status: string;
            summary: string;
            /** Format: int32 */
            gapCount: number | string;
            tags?: null | components["schemas"]["AiDiagnosisTagQuality"][];
        };
        AiDiagnosisRawLink: {
            kind: string;
            id: string;
            label: string;
            uiPath: string;
            apiPath?: null | string;
        };
        AiDiagnosisReportLink: {
            label: string;
            uiPath: string;
            apiPath?: null | string;
        };
        AiDiagnosisTagQuality: {
            /** Format: int32 */
            tagId: number | string;
            tagName: null | string;
            /** Format: int32 */
            samples: number | string;
            /** Format: int32 */
            goodSamples: number | string;
            /** Format: int32 */
            badSamples: number | string;
            /** Format: int32 */
            simulatedSamples: number | string;
            /** Format: int64 */
            firstTs: null | number | string;
            /** Format: int64 */
            lastTs: null | number | string;
            /** Format: double */
            min: null | number | string;
            /** Format: double */
            max: null | number | string;
            /** Format: double */
            last: null | number | string;
        };
        AiDiagnosisTimeRange: {
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            /** Format: int64 */
            anchorTs?: null | number | string;
            /** Format: int64 */
            shiftEndTs?: null | number | string;
            /** Format: int32 */
            shiftId?: null | number | string;
            shiftName?: null | string;
            /** Format: int32 */
            windowMinutes?: null | number | string;
            basis?: null | string;
        };
        AiDowntimeItem: {
            /** Format: int64 */
            eventId: number | string;
            /** Format: int32 */
            lineId: number | string;
            lineName: string;
            /** Format: int32 */
            areaId: number | string;
            /** Format: int32 */
            shiftId: number | string;
            shiftName: string;
            /** Format: int64 */
            startTs: number | string;
            /** Format: int64 */
            endTs: null | number | string;
            /** Format: int64 */
            clippedStartTs: number | string;
            /** Format: int64 */
            clippedEndTs: number | string;
            /** Format: int64 */
            durationMs: number | string;
            /** Format: double */
            durationMinutes: number | string;
            ongoing: boolean;
            clipped: boolean;
            state: string;
            classification: string;
            source: string;
            confirmed: boolean;
            /** Format: int32 */
            reasonId: null | number | string;
            reasonCode: null | string;
            reasonName: null | string;
            isPlanned: boolean;
            lossCategory: null | string;
            /** Format: int32 */
            alarmEventId: null | number | string;
            note: null | string;
            uiPath: string;
            apiPath: string;
        };
        AiRealtimeResponse: {
            items: unknown[];
            /** Format: int32 */
            count: number | string;
            missingTagIds: (number | string)[];
            /** Format: int64 */
            dataAsOf: number | string;
        };
        AiReportsResponse: {
            type: string;
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            series: unknown[];
            /** Format: int64 */
            dataAsOf: number | string;
        };
        AiShiftDowntimeAnswer: {
            diagnosis: string;
            question: string;
            /** Format: int64 */
            dataAsOf: number | string;
            timeRange: components["schemas"]["AiDiagnosisTimeRange"];
            answer: components["schemas"]["AiShiftDowntimeConclusion"];
            devices: components["schemas"]["AiDiagnosisDevice"][];
            verifiedSequence: components["schemas"]["AiDiagnosisEvent"][];
            checkCandidates: components["schemas"]["AiDiagnosisCheckCandidate"][];
            quality: components["schemas"]["AiDiagnosisQuality"];
            gaps: components["schemas"]["AiDiagnosisGap"][];
            links: components["schemas"]["AiDiagnosisLinks"];
            hasAnswer?: boolean;
            summary?: null | string;
        };
        AiShiftDowntimeConclusion: {
            hasAnswer: boolean;
            summary: string;
            longest: null | components["schemas"]["AiDowntimeItem"];
            top: components["schemas"]["AiDowntimeItem"][];
            /** Format: int32 */
            confirmedEventCount: number | string;
            /** Format: int32 */
            unconfirmedEventCount: number | string;
            /** Format: int32 */
            lineCount: number | string;
            /** Format: int32 */
            lineCountWithoutShift: number | string;
            /** Format: int64 */
            measuredTo: number | string;
        };
        AiSnNgAnswer: {
            diagnosis: string;
            question: string;
            /** Format: int64 */
            dataAsOf: number | string;
            timeRange: components["schemas"]["AiDiagnosisTimeRange"];
            answer: components["schemas"]["AiSnNgConclusion"];
            devices: components["schemas"]["AiDiagnosisDevice"][];
            verifiedSequence: components["schemas"]["AiDiagnosisEvent"][];
            checkCandidates: components["schemas"]["AiDiagnosisCheckCandidate"][];
            quality: components["schemas"]["AiDiagnosisQuality"];
            gaps: components["schemas"]["AiDiagnosisGap"][];
            links: components["schemas"]["AiDiagnosisLinks"];
            hasAnswer?: boolean;
            summary?: null | string;
        };
        AiSnNgConclusion: {
            hasAnswer: boolean;
            summary: string;
            verdict: string;
            targetRecord: null | components["schemas"]["AiSnNgRecord"];
            /** Format: int32 */
            recordCount: number | string;
            /** Format: int32 */
            failedFieldCount: number | string;
            failedInspection: null | components["schemas"]["AiSnNgInspection"];
            inspections: components["schemas"]["AiSnNgInspection"][];
        };
        AiSnNgField: {
            name: string;
            /** Format: int32 */
            tagId: number | string;
            tagName: null | string;
            /** Format: double */
            value: number | string;
            unit: null | string;
            outcome: null | string;
            /** Format: double */
            passValue: null | number | string;
            /** Format: double */
            failValue: null | number | string;
            /** Format: int64 */
            ts: null | number | string;
            quality: null | string;
            simulated: null | boolean;
            explanation: null | string;
        };
        AiSnNgInspection: {
            /** Format: int32 */
            id: number | string;
            /** Format: int64 */
            ts: number | string;
            inspector: string;
            result: string;
            defectCode: null | string;
            defectName: null | string;
            note: string;
            failedItems: components["schemas"]["AiSnNgQualityItem"][];
            uiPath: string;
            apiPath: string;
        };
        AiSnNgQualityItem: {
            /** Format: int64 */
            itemId: number | string;
            /** Format: int32 */
            seq: number | string;
            name: string;
            unit: null | string;
            /** Format: double */
            nominal: null | number | string;
            /** Format: double */
            lowerTolerance: null | number | string;
            /** Format: double */
            upperTolerance: null | number | string;
            /** Format: double */
            measuredValue: null | number | string;
            passed: boolean;
            note: null | string;
            explanation: null | string;
        };
        AiSnNgRecord: {
            /** Format: int64 */
            id: number | string;
            source: string;
            /** Format: int32 */
            jobId: number | string;
            jobName: string;
            sn: string;
            /** Format: int64 */
            ts: number | string;
            outcome: string;
            acknowledged: boolean;
            simulated: boolean;
            runKind: string;
            /** Format: int64 */
            sampledTs: null | number | string;
            /** Format: int64 */
            originalRecordId: null | number | string;
            fields: components["schemas"]["AiSnNgField"][];
            failedFields: components["schemas"]["AiSnNgField"][];
            uiPath: string;
            apiPath: string;
        };
        AiTagsResponse: {
            items: unknown[];
            /** Format: int32 */
            count: number | string;
            /** Format: int64 */
            dataAsOf: number | string;
        };
        AiTrendsResponse: {
            series: unknown[];
            resolution: string;
            downsampled: boolean;
            /** Format: int32 */
            pointLimit: number | string;
            truncated: boolean;
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            /** Format: int64 */
            dataAsOf: number | string;
        };
        /** @enum {unknown} */
        AlarmActiveWhen: "On" | "Off" | "Change";
        AlarmAnalyticsThresholds: {
            /** Format: int32 */
            operatorPositions?: number | string;
            /** Format: double */
            acceptablePer10Min?: number | string;
            /** Format: double */
            manageablePer10Min?: number | string;
            /** Format: int32 */
            floodStartPer10Min?: number | string;
            /** Format: int32 */
            floodEndPer10Min?: number | string;
            /** Format: int32 */
            chatterCount?: number | string;
            /** Format: int32 */
            chatterWindowSec?: number | string;
            /** Format: int32 */
            fleetingSec?: number | string;
            /** Format: double */
            standingHours?: number | string;
            /** Format: double */
            staleHours?: number | string;
            /** Format: int32 */
            consequentialWindowSec?: number | string;
            /** Format: int32 */
            consequentialMinCount?: number | string;
            /** Format: double */
            consequentialMinRatio?: number | string;
            /** Format: double */
            frequentPerDay?: number | string;
            /** Format: double */
            targetLowPercent?: number | string;
            /** Format: double */
            targetMediumPercent?: number | string;
            /** Format: double */
            targetHighPercent?: number | string;
            /** Format: int32 */
            topN?: number | string;
        };
        /** @enum {unknown} */
        AlarmCategory: "Process" | "Equipment" | "Safety" | "Diagnostic";
        /** @enum {unknown} */
        AlarmConsequence: "Minor" | "Major" | "Severe" | "Safety";
        AlarmDeviceTrendBucket: {
            /** Format: int64 */
            startTs: number | string;
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            annunciated: number | string;
            /** Format: int32 */
            critical: number | string;
            /** Format: int32 */
            warning: number | string;
        };
        AlarmIncidentEvent: {
            /** Format: int64 */
            id: number | string;
            /** Format: int32 */
            tagId: null | number | string;
            /** Format: int32 */
            deviceId: null | number | string;
            /** Format: int32 */
            gatewayId: null | number | string;
            /** Format: int32 */
            ruleId: null | number | string;
            message: string;
            level: components["schemas"]["AlarmLevel"];
            category: components["schemas"]["AlarmCategory"];
            /** Format: int64 */
            startTs: number | string;
            /** Format: int64 */
            endTs: null | number | string;
            state: string;
            acknowledged: boolean;
            recovered: boolean;
            firstUp: boolean;
            firstOut: boolean;
            shelved: boolean;
            suppressed: boolean;
            simulated: boolean;
        };
        AlarmIncidentGroup: {
            /** Format: int32 */
            deviceId: null | number | string;
            deviceName: string;
            /** Format: int64 */
            startTs: number | string;
            /** Format: int64 */
            endTs: number | string;
            events: components["schemas"]["AlarmIncidentEvent"][];
            firstEvent: components["schemas"]["AlarmIncidentEvent"];
            rootCause: null | components["schemas"]["AlarmRootCauseHint"];
        };
        AlarmIncidentReport: {
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            /** Format: int32 */
            windowMinutes: number | string;
            groups: components["schemas"]["AlarmIncidentGroup"][];
        };
        /** @enum {unknown} */
        AlarmLevel: "Info" | "Warning" | "Critical";
        AlarmNoteRequest: {
            note: null | string;
        };
        AlarmOutOfServiceRequest: {
            outOfService: boolean;
            reason: null | string;
        };
        AlarmPageResponse: {
            items: unknown[];
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            offset: number | string;
            /** Format: int32 */
            limit: number | string;
            capped: boolean;
        };
        AlarmReviewCluster: {
            key: string;
            /** Format: int32 */
            deviceId: null | number | string;
            deviceName: null | string;
            /** Format: int64 */
            startTs: number | string;
            /** Format: int64 */
            endTs: number | string;
            /** Format: int32 */
            count: number | string;
            /** Format: int32 */
            annunciated: number | string;
            /** Format: int32 */
            critical: number | string;
            /** Format: int32 */
            warning: number | string;
            /** Format: int32 */
            info: number | string;
            firstOut: null | components["schemas"]["AlarmTimelineEvent"];
            eventIds: (number | string)[];
            deviceTrend: components["schemas"]["AlarmDeviceTrendBucket"][];
        };
        AlarmReviewResult: {
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            loaded: number | string;
            truncated: boolean;
            timeline: components["schemas"]["AlarmTimelineEvent"][];
            activities: components["schemas"]["AlarmTimelineActivity"][];
            clusters: components["schemas"]["AlarmReviewCluster"][];
        };
        AlarmRollupRebuildRequest: {
            /** Format: int32 */
            days: number | string;
        };
        AlarmRootCauseHint: {
            code: string;
            evidenceEventIds: (number | string)[];
        };
        AlarmRule: {
            /** Format: int32 */
            id?: number | string;
            key?: string;
            /** Format: int32 */
            tagId?: number | string;
            type?: components["schemas"]["AlarmRuleType"];
            activeWhen?: components["schemas"]["AlarmActiveWhen"];
            /** Format: double */
            threshold?: number | string;
            level?: components["schemas"]["AlarmLevel"];
            category?: components["schemas"]["AlarmCategory"];
            consequence?: components["schemas"]["AlarmConsequence"];
            /** Format: int32 */
            responseTimeSec?: number | string;
            autoPriority?: boolean;
            /** Format: int64 */
            revision?: number | string;
            /** Format: int32 */
            delaySec?: number | string;
            /** Format: double */
            recoverDeadband?: number | string;
            enabled?: boolean;
            message?: null | string;
            messageEn?: null | string;
            causeEn?: null | string;
            actionEn?: null | string;
            cause?: null | string;
            action?: null | string;
            /** Format: int32 */
            bitIndex?: null | number | string;
            expression?: null | string;
            /** Format: int32 */
            offDelaySec?: number | string;
            /** Format: int32 */
            suppressTagId?: null | number | string;
            suppressMode?: components["schemas"]["AlarmSuppressMode"];
            outOfService?: boolean;
            outOfServiceReason?: null | string;
        };
        AlarmRuleImportResult: {
            /** Format: int32 */
            created: number | string;
            /** Format: int32 */
            updated: number | string;
            /** Format: int32 */
            skipped: number | string;
            errors: string[];
            /**
             * Format: int32
             * @default 0
             */
            conflicts: number | string;
        };
        AlarmRuleRequest: {
            /** Format: int32 */
            tagId: number | string;
            type: components["schemas"]["AlarmRuleType"];
            /** Format: double */
            threshold: number | string;
            level: components["schemas"]["AlarmLevel"];
            /** Format: int32 */
            delaySec: number | string;
            /** Format: double */
            recoverDeadband: number | string;
            enabled: boolean;
            message: null | string;
            /**
             * Format: int32
             * @default 0
             */
            offDelaySec: number | string;
            /** Format: int32 */
            suppressTagId?: null | number | string;
            suppressMode?: components["schemas"]["AlarmSuppressMode"];
            cause?: null | string;
            action?: null | string;
            activeWhen?: components["schemas"]["AlarmActiveWhen"];
            category?: components["schemas"]["AlarmCategory"];
            consequence?: components["schemas"]["AlarmConsequence"];
            /**
             * Format: int32
             * @default 600
             */
            responseTimeSec: number | string;
            /** @default false */
            autoPriority: boolean;
            messageEn?: null | string;
            causeEn?: null | string;
            actionEn?: null | string;
            /** Format: int32 */
            bitIndex?: null | number | string;
            expression?: null | string;
            /** Format: int64 */
            revision?: null | number | string;
        };
        AlarmRuleSimulateRequest: {
            /** Format: double */
            value: number | string;
            quality?: components["schemas"]["TagQuality"];
            /** Format: double */
            previousValue?: null | number | string;
            references?: null | {
                [key: string]: number | string;
            };
            referenceQualities?: null | {
                [key: string]: components["schemas"]["TagQuality"];
            };
        };
        /** @enum {unknown} */
        AlarmRuleType: "High" | "HighHigh" | "Low" | "LowLow" | "StateChange" | "Discrete" | "BadQuality" | "Expression";
        AlarmShelve: {
            /** Format: int32 */
            id?: number | string;
            /** Format: int32 */
            ruleId?: number | string;
            reason?: string;
            user?: string;
            /** Format: int64 */
            startTs?: number | string;
            /** Format: int64 */
            untilTs?: number | string;
            /** Format: int64 */
            clearedTs?: null | number | string;
            clearedBy?: null | string;
        };
        AlarmShelveRequest: {
            /** Format: int32 */
            minutes: number | string;
            reason: null | string;
        };
        /** @enum {unknown} */
        AlarmSuppressMode: "None" | "WhenOn" | "WhenOff";
        AlarmThresholdsRequest: {
            thresholds: components["schemas"]["AlarmAnalyticsThresholds"];
            /**
             * Format: int64
             * @default 0
             */
            revision: number | string;
        };
        AlarmTimelineActivity: {
            /** Format: int64 */
            id: number | string;
            /** Format: int32 */
            alarmEventId: number | string;
            /** Format: int64 */
            ts: number | string;
            user: null | string;
            action: string;
            note: null | string;
        };
        AlarmTimelineEvent: {
            /** Format: int32 */
            id: number | string;
            /** Format: int32 */
            ruleId: null | number | string;
            /** Format: int32 */
            tagId: null | number | string;
            /** Format: int32 */
            deviceId: null | number | string;
            /** Format: int32 */
            gatewayId: null | number | string;
            level: components["schemas"]["AlarmLevel"];
            category: components["schemas"]["AlarmCategory"];
            /** Format: int64 */
            startTs: number | string;
            /** Format: int64 */
            endTs: null | number | string;
            /** Format: int64 */
            ackTs: null | number | string;
            ackUser: null | string;
            shelved: boolean;
            suppressed: boolean;
            chattering: boolean;
            firstOut: boolean;
            firstUp: boolean;
            /** Format: double */
            value: number | string;
            message: string;
            source: string;
            simulated: boolean;
        };
        AlarmUnshelveRequest: {
            reason: null | string;
        };
        AlarmVerifyDelta: {
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            critical: number | string;
            /** Format: int32 */
            fleeting: number | string;
            /** Format: int32 */
            chatterEpisodes: number | string;
        };
        AlarmVerifyRange: {
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            annunciated: number | string;
            /** Format: int32 */
            critical: number | string;
            /** Format: int32 */
            fleeting: number | string;
            /** Format: int32 */
            chatterEpisodes: number | string;
        };
        AlarmVerifyResponse: {
            /** Format: int32 */
            ruleId: number | string;
            /** Format: int64 */
            beforeFrom: number | string;
            /** Format: int64 */
            beforeTo: number | string;
            /** Format: int64 */
            afterFrom: number | string;
            /** Format: int64 */
            afterTo: number | string;
            before: components["schemas"]["AlarmVerifyRange"];
            after: components["schemas"]["AlarmVerifyRange"];
            delta: components["schemas"]["AlarmVerifyDelta"];
        };
        AlarmWorkOrderCandidateBatchResult: {
            items: components["schemas"]["AlarmWorkOrderCandidateView"][];
            /** Format: int32 */
            created: number | string;
            /** Format: int32 */
            merged: number | string;
        };
        AlarmWorkOrderCandidateConvertResult: {
            /** Format: int32 */
            candidateId: number | string;
            /** Format: int32 */
            orderId: number | string;
            reused: boolean;
        };
        AlarmWorkOrderCandidateRequest: {
            alarmEventIds?: null | (number | string)[];
            /** Format: int32 */
            alarmEventId?: null | number | string;
            faultCode?: null | string;
            title?: null | string;
            description?: null | string;
            priority?: null | components["schemas"]["WorkOrderPriority"];
            /** Format: int32 */
            assetId?: null | number | string;
        };
        /** @enum {unknown} */
        AlarmWorkOrderCandidateStatus: "Pending" | "Converted" | "Dismissed";
        AlarmWorkOrderCandidateView: {
            /** Format: int32 */
            id: number | string;
            /** Format: int32 */
            deviceId: null | number | string;
            /** Format: int32 */
            assetId: null | number | string;
            /** Format: int32 */
            areaId: number | string;
            faultCode: string;
            title: string;
            description: string;
            message: string;
            priority: components["schemas"]["WorkOrderPriority"];
            /** Format: int32 */
            alarmCount: number | string;
            alarmEventIds: (number | string)[];
            /** Format: int64 */
            firstAlarmTs: number | string;
            /** Format: int64 */
            lastAlarmTs: number | string;
            maxAlarmLevel: components["schemas"]["AlarmLevel"];
            status: components["schemas"]["AlarmWorkOrderCandidateStatus"];
            /** Format: int32 */
            workOrderId: null | number | string;
            /** Format: int64 */
            createdTs: number | string;
            /** Format: int64 */
            updatedTs: number | string;
        };
        /** @enum {unknown} */
        AnnunciatorChannelKind: "Horn" | "Beacon" | "TowerRed" | "TowerYellow" | "TowerBlue" | "TowerGreen";
        /** @enum {unknown} */
        AnnunciatorLatchMode: "Follow" | "Latch";
        AnnunciatorLevelMapInput: {
            level: components["schemas"]["AlarmLevel"];
            horn: boolean;
            beacon: boolean;
            towerRed: boolean;
            towerYellow: boolean;
            towerBlue: boolean;
            towerGreen: boolean;
            flash: boolean;
            soundKey: null | string;
        };
        AnnunciatorOutputInput: {
            kind: components["schemas"]["AnnunciatorChannelKind"];
            /** Format: int32 */
            tagId: number | string;
            /** Format: double */
            activeValue: number | string;
            /** Format: double */
            inactiveValue: number | string;
            enabled: boolean;
        };
        AnnunciatorPanelInput: {
            name: string;
            /** Format: int32 */
            areaId: null | number | string;
            enabled: boolean;
            latchMode: components["schemas"]["AnnunciatorLatchMode"];
            /** Format: int32 */
            silenceMinutes: number | string;
            /** Format: int32 */
            flashOnMs: number | string;
            /** Format: int32 */
            flashOffMs: number | string;
            /** Format: int32 */
            criticalFlashOnMs: number | string;
            /** Format: int32 */
            criticalFlashOffMs: number | string;
            browserSound: boolean;
            outputs: null | components["schemas"]["AnnunciatorOutputInput"][];
            levels: null | components["schemas"]["AnnunciatorLevelMapInput"][];
            /** Format: int64 */
            revision?: null | number | string;
        };
        /** @enum {unknown} */
        ArchiveMode: "None" | "OnChange" | "Periodic";
        AreaRequest: {
            name: string;
            description: null | string;
            /** Format: int64 */
            revision?: null | number | string;
        };
        Asset: {
            /** Format: int32 */
            id?: number | string;
            code?: string;
            name?: string;
            category?: string;
            model?: string;
            manufacturer?: string;
            serialNumber?: string;
            location?: string;
            /** Format: int32 */
            areaId?: number | string;
            /** Format: int32 */
            deviceId?: null | number | string;
            status?: components["schemas"]["AssetStatus"];
            /** Format: int64 */
            commissionedTs?: null | number | string;
            /** Format: int64 */
            warrantyUntilTs?: null | number | string;
            description?: string;
            enabled?: boolean;
            /** Format: int64 */
            createdTs?: number | string;
            /** Format: int64 */
            updatedTs?: number | string;
            updatedBy?: string;
        };
        AssetMaintenanceView: {
            openOrders: components["schemas"]["MaintenanceWorkOrder"][];
            recentOrders: components["schemas"]["MaintenanceWorkOrder"][];
            partUsages: components["schemas"]["AssetPartUsage"][];
            plans: components["schemas"]["MaintenancePlan"][];
        };
        AssetPartUsage: {
            /** Format: int64 */
            ts: number | string;
            /** Format: int32 */
            partId: number | string;
            partCode: string;
            partName: string;
            unit: string;
            /** Format: double */
            quantity: number | string;
            orderNumber: null | string;
            operator: string;
            note: string;
            requestNo?: null | string;
        };
        AssetRequest: {
            code: string;
            name: string;
            category: null | string;
            model: null | string;
            manufacturer: null | string;
            serialNumber: null | string;
            location: null | string;
            /** Format: int32 */
            areaId: null | number | string;
            /** Format: int32 */
            deviceId: null | number | string;
            status: components["schemas"]["AssetStatus"];
            /** Format: int64 */
            commissionedTs: null | number | string;
            /** Format: int64 */
            warrantyUntilTs: null | number | string;
            description: null | string;
            /** @default true */
            enabled: boolean;
            statusReason?: null | string;
        };
        /** @enum {unknown} */
        AssetStatus: "InService" | "Standby" | "Maintenance" | "Retired";
        AssignmentItem: {
            /** Format: int32 */
            roleId: number | string;
            /** Format: int32 */
            areaId: null | number | string;
        };
        AssignmentsRequest: {
            assignments: components["schemas"]["AssignmentItem"][];
        };
        AuditDeadLetter: {
            /** Format: int64 */
            id?: number | string;
            /** Format: int64 */
            sourceId?: number | string;
            payload?: string;
            errorMessage?: string;
            /** Format: int64 */
            failedTs?: number | string;
            /** Format: int32 */
            retryCount?: number | string;
            resolved?: boolean;
            /** Format: int64 */
            resolvedTs?: null | number | string;
        };
        /** @enum {unknown} */
        AuditDeadLetterReplayOutcome: "Replayed" | "NotFound" | "AlreadyResolved" | "InvalidPayload";
        AuditDeadLetterReplayRequest: {
            payload: null | string;
        };
        AuditDeadLetterReplayResult: {
            outcome: components["schemas"]["AuditDeadLetterReplayOutcome"];
            error?: null | string;
        };
        /**
         * @default Hold
         * @enum {unknown}
         */
        BadQualityPolicy: "Hold" | "Skip" | "Zero";
        /** @enum {unknown} */
        ByteOrder: "ABCD" | "BADC" | "CDAB" | "DCBA";
        CalcJobExecution: {
            /** Format: int64 */
            id?: number | string;
            /** Format: int32 */
            jobId?: number | string;
            /** Format: int64 */
            publicationId?: null | number | string;
            /** Format: int64 */
            scriptRevision?: number | string;
            libraryVersions?: string;
            policyVersion?: string;
            executorVersion?: string;
            terminationReason?: string;
            /** Format: double */
            elapsedMs?: number | string;
            success?: boolean;
            error?: null | string;
            /** Format: int64 */
            ts?: number | string;
        };
        /** @enum {unknown} */
        CalcJobKind: "Accumulator" | "RunHours" | "Energy" | "Script" | "CSharp";
        CalcJobRequest: {
            name: string;
            kind: components["schemas"]["CalcJobKind"];
            /** @default true */
            enabled: boolean;
            /**
             * Format: int32
             * @default 1
             */
            areaId: number | string;
            /**
             * Format: int32
             * @default 1000
             */
            intervalMs: number | string;
            /** Format: int32 */
            inputTagId?: null | number | string;
            mode?: components["schemas"]["AccumulatorMode"];
            /**
             * Format: double
             * @default 1
             */
            factor: number | string;
            /** Format: double */
            counterMax?: null | number | string;
            /** Format: double */
            maxDelta?: null | number | string;
            badQuality?: components["schemas"]["BadQualityPolicy"];
            /**
             * Format: int32
             * @default 60
             */
            maxGapSec: number | string;
            /**
             * Format: double
             * @default 0.5
             */
            runThreshold: number | string;
            /** Format: double */
            maintenanceHours?: null | number | string;
            resetPeriod?: components["schemas"]["CalcResetPeriod"];
            shiftStarts?: null | string;
            touJson?: null | string;
            script?: null | string;
            readTags?: null | string;
            writeTags?: null | string;
            unit?: null | string;
            /**
             * Format: int64
             * @default 0
             */
            revision: number | string;
            trigger?: components["schemas"]["CalcTrigger"];
            /**
             * Format: double
             * @default 0
             */
            changeDeadband: number | string;
            /**
             * Format: int32
             * @default 1000
             */
            changeCooldownMs: number | string;
            alarmMinLevel?: components["schemas"]["AlarmLevel"];
            /** @default true */
            alarmOnRaise: boolean;
            /** @default false */
            alarmOnAck: boolean;
            /** @default false */
            alarmOnRecover: boolean;
            /**
             * Format: int32
             * @default 0
             */
            historyWindowSec: number | string;
            /** @default false */
            alarmSnapshot: boolean;
            libraries?: null | string;
            /** Format: double */
            previewArgument?: null | number | string;
            previewInputs?: null | components["schemas"]["ScriptPreviewOverride"][];
        };
        /**
         * @default Day
         * @enum {unknown}
         */
        CalcResetPeriod: "None" | "Shift" | "Day" | "Month";
        /**
         * @default Periodic
         * @enum {unknown}
         */
        CalcTrigger: "Periodic" | "OnChange" | "OnAlarm" | "OnStartup";
        CalculatedTagRequest: {
            name: string;
            expression: string;
            description?: null | string;
            unit?: null | string;
            /** @default true */
            enabled: boolean;
            /**
             * Format: int32
             * @default 1000
             */
            intervalMs: number | string;
            /**
             * Format: int32
             * @default 15000
             */
            inputMaxAgeMs: number | string;
            archiveMode?: components["schemas"]["ArchiveMode"];
            /**
             * Format: double
             * @default 0
             */
            deadband: number | string;
            /**
             * Format: int32
             * @default 600
             */
            archivePeriodSec: number | string;
            /**
             * Format: int64
             * @default 0
             */
            revision: number | string;
            /** Format: int32 */
            areaId?: null | number | string;
        };
        CalculationAbnormalImpact: {
            /** Format: int32 */
            tagId: number | string;
            name: string;
            windows: components["schemas"]["CalculationAbnormalWindow"][];
            downstream: components["schemas"]["CalculationDownstreamEffect"][];
        };
        CalculationAbnormalWindow: {
            /** Format: int32 */
            tagId: number | string;
            name: string;
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            kind: string;
            reason: string;
            /** Format: int32 */
            samples: number | string;
        };
        CalculationCompareResult: {
            kind: string;
            /** Format: int32 */
            targetId: null | number | string;
            name: string;
            oldFormula: string;
            /** Format: int64 */
            oldFormulaVersion: null | number | string;
            newFormula: string;
            /** Format: int64 */
            newFormulaVersion: number | string;
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            timeZoneId: string;
            /** Format: int64 */
            calendarVersion: number | string;
            outputs: components["schemas"]["CalculationOutputDiff"][];
            abnormalImpacts: components["schemas"]["CalculationAbnormalImpact"][];
            samples: components["schemas"]["CalculationReplaySample"][];
            truncated: boolean;
            summary: string;
            jobSamples?: null | components["schemas"]["CalculationJobReplaySample"][];
        };
        CalculationDownstreamEffect: {
            /** Format: int32 */
            tagId: number | string;
            name: string;
            output: string;
            /** Format: int32 */
            abnormalSamples: number | string;
            /** Format: int32 */
            changedSamples: number | string;
            /** Format: double */
            maxDelta: null | number | string;
            example: null | string;
        };
        CalculationExplanation: {
            kind: string;
            /** Format: int32 */
            tagId: number | string;
            name: string;
            output: string;
            unit: null | string;
            /** Format: int64 */
            formulaVersion: number | string;
            formula: string;
            /** Format: int64 */
            evaluatedAtTs: number | string;
            /** Format: double */
            value: null | number | string;
            quality: components["schemas"]["TagQuality"];
            simulated: boolean;
            error: null | string;
            inputs: components["schemas"]["CalculationInputTrace"][];
            /** Format: int32 */
            jobId?: null | number | string;
            periodKey?: null | string;
            timeZoneId?: null | string;
            /** Format: int64 */
            calendarVersion?: null | number | string;
            treatment?: null | string;
            source?: null | string;
            /** Format: int64 */
            sourceTs?: null | number | string;
            /** Format: int64 */
            configVersion?: null | number | string;
            chain?: null | components["schemas"]["CalculationNodeTrace"][];
        };
        CalculationExplanationDetail: {
            explanation: components["schemas"]["CalculationExplanation"];
            versions: components["schemas"]["CalculationExplanation"][];
            /** Format: int64 */
            currentFormulaVersion: null | number | string;
        };
        CalculationInputTrace: {
            /** Format: int32 */
            tagId: number | string;
            name: string;
            /** Format: double */
            value: null | number | string;
            /** Format: int64 */
            ts: null | number | string;
            unit: null | string;
            quality: null | components["schemas"]["TagQuality"];
            simulated: boolean;
            /** Format: int64 */
            ageMs: null | number | string;
            /** Format: int32 */
            maxAgeMs: null | number | string;
            fresh: boolean;
            abnormal: boolean;
            issue: null | string;
            treatment?: null | string;
            /** Format: int64 */
            sourceTs?: null | number | string;
        };
        CalculationJobReplaySample: {
            /** Format: int64 */
            ts: number | string;
            oldOutputs: {
                [key: string]: null | number | string;
            };
            newOutputs: {
                [key: string]: null | number | string;
            };
            oldQuality: string;
            newQuality: string;
            simulated: boolean;
            abnormalInput: boolean;
        };
        CalculationNodeTrace: {
            /** Format: int32 */
            tagId: number | string;
            name: string;
            formula: string;
            /** Format: int64 */
            formulaVersion: number | string;
            /** Format: int64 */
            evaluatedAtTs: number | string;
            /** Format: double */
            value: null | number | string;
            quality: components["schemas"]["TagQuality"];
            simulated: boolean;
            error: null | string;
            inputs: components["schemas"]["CalculationInputTrace"][];
        };
        CalculationOutputDiff: {
            output: string;
            /** Format: int32 */
            tagId: number | string;
            /** Format: double */
            oldValue: null | number | string;
            /** Format: double */
            newValue: null | number | string;
            /** Format: double */
            delta: null | number | string;
            /** Format: double */
            maxAbsDelta: null | number | string;
            /** Format: double */
            meanAbsDelta: null | number | string;
            /** Format: int32 */
            sampleCount: number | string;
            /** Format: int32 */
            changedSamples: number | string;
            /** Format: int32 */
            oldGoodSamples: number | string;
            /** Format: int32 */
            newGoodSamples: number | string;
            /** Format: int32 */
            abnormalInputSamples: number | string;
            /** Format: int32 */
            changedDuringAbnormal: number | string;
            /** Format: double */
            maxDeltaDuringAbnormal: null | number | string;
        };
        CalculationReplaySample: {
            /** Format: int64 */
            ts: number | string;
            /** Format: double */
            oldValue: null | number | string;
            oldQuality: null | string;
            /** Format: double */
            newValue: null | number | string;
            newQuality: null | string;
            simulated: boolean;
            abnormalInput: boolean;
        };
        ChannelRequest: {
            name: string;
            protocol: components["schemas"]["ProtocolType"];
            description?: null | string;
            host?: null | string;
            /**
             * Format: int32
             * @default 502
             */
            port: number | string;
            serialPort?: null | string;
            /**
             * Format: int32
             * @default 9600
             */
            baudRate: number | string;
            /**
             * Format: int32
             * @default 8
             */
            dataBits: number | string;
            parity?: components["schemas"]["SerialParity"];
            stopBits?: components["schemas"]["SerialStopBits"];
            /**
             * Format: int32
             * @default 3000
             */
            timeoutMs: number | string;
            /** @default true */
            enabled: boolean;
            /** Format: int64 */
            revision?: null | number | string;
        };
        ChannelTestRequest: {
            recipients: null | string;
        };
        CollectorDeviceStatus: {
            /** Format: int32 */
            deviceId: number | string;
            name: string;
            online: boolean;
            error: null | string;
            /** Format: int64 */
            lastPollTs: number | string;
            /** Format: double */
            lastCycleMs: number | string;
            /** Format: int32 */
            tagCount: number | string;
            /** Format: int32 */
            reconnectAttempts: number | string;
            /** Format: int64 */
            commFailures: number | string;
            /** Format: int64 */
            statusTs?: null | number | string;
            errorCause?: components["schemas"]["DeviceErrorCause"];
        };
        CommandApprovalInfo: {
            /** Format: uuid */
            id: string;
            kind: string;
            status: string;
            /** Format: int32 */
            tagId: null | number | string;
            /** Format: double */
            value: null | number | string;
            text: null | string;
            requestedBy: string;
            /** Format: int32 */
            requestedByUserId: number | string;
            /** Format: int64 */
            requestedTs: number | string;
            /** Format: int64 */
            expiresTs: number | string;
            decidedBy: null | string;
            /** Format: int32 */
            decidedByUserId: null | number | string;
            /** Format: int64 */
            decidedTs: null | number | string;
            comment: null | string;
            message: null | string;
        };
        CommandFeedbackEntry: {
            /** Format: int64 */
            ts: number | string;
            userName: string;
            action: string;
            result: string;
        };
        CommandRequest: {
            /** Format: int32 */
            tagId: number | string;
            /**
             * Format: double
             * @default 0
             */
            value: number | string;
            /** Format: uuid */
            requestId?: null | string;
            /** @default false */
            confirmed: boolean;
            text?: null | string;
        };
        CommandResultResponse: {
            success: boolean;
            message: string;
            /** Format: double */
            readBack: null | number | string;
            readBackText: null | string;
            /** Format: uuid */
            commandId: null | string;
            outcome: null | components["schemas"]["GatewayCommandOutcome"];
            pending: boolean;
            /** Format: uuid */
            approvalId: null | string;
            refusals: null | string[];
        };
        CommandTrackingStatus: {
            /** Format: uuid */
            id: string;
            source: string;
            payloadType: string;
            /** Format: int32 */
            gatewayId: null | number | string;
            /** Format: int32 */
            deviceId: null | number | string;
            /** Format: int32 */
            tagId: null | number | string;
            /** Format: double */
            value: null | number | string;
            text: null | string;
            state: string;
            /** Format: int64 */
            createdTs: number | string;
            /** Format: int64 */
            expiresTs: null | number | string;
            /** Format: int64 */
            completedTs: null | number | string;
            result: null | components["schemas"]["GatewayCommandResult"];
            approval: null | components["schemas"]["CommandApprovalInfo"];
            feedback: components["schemas"]["CommandFeedbackEntry"][];
            manualCheckRequired: boolean;
            manualCheckMessage: null | string;
        };
        /**
         * @default Skip
         * @enum {unknown}
         */
        ConflictResolution: "Overwrite" | "Skip" | "Rename";
        ControlAuditItem: {
            /** Format: int64 */
            id: number | string;
            /** Format: int64 */
            ts: number | string;
            userName: string;
            action: string;
            category: string;
            result: null | string;
            /** Format: int32 */
            areaId: null | number | string;
            areaName: null | string;
            targetType: null | string;
            targetId: null | string;
            oldValue: null | string;
            newValue: null | string;
            details: null | string;
        };
        ControlAuditPage: {
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            page: number | string;
            /** Format: int32 */
            pageSize: number | string;
            items: components["schemas"]["ControlAuditItem"][];
        };
        ControlCheck: {
            /** Format: int32 */
            tagId: number | string;
            tagName: string;
            /** Format: double */
            current: null | number | string;
            refusals: string[];
            requireConfirm: boolean;
            dualApproval: boolean;
            /** Format: double */
            limitMin: null | number | string;
            /** Format: double */
            limitMax: null | number | string;
            /** Format: double */
            maxStep: null | number | string;
            feedback: null | string;
            mode: components["schemas"]["DeviceControlMode"];
            lockouts: string[];
            currentQuality?: null | components["schemas"]["TagQuality"];
            qualityReason?: null | string;
            refusalItems?: components["schemas"]["ControlRefusal"][];
        };
        ControlCheckRequest: {
            /** Format: int32 */
            tagId: number | string;
            /** Format: double */
            value: number | string;
        };
        /** @enum {unknown} */
        ControlLockoutKind: "NoOperate" | "Maintenance";
        ControlPointRequest: {
            requireConfirm: boolean;
            requireFreshReference: boolean;
            dualApproval: boolean;
            /** Format: int32 */
            approvalTimeoutSec: number | string;
            permitExpression: null | string;
            permitMessage: null | string;
            /** Format: double */
            limitMin: null | number | string;
            /** Format: double */
            limitMax: null | number | string;
            /** Format: double */
            maxStep: null | number | string;
            feedbackExpression: null | string;
            /** Format: int32 */
            feedbackTimeoutMs: number | string;
        };
        ControlRefusal: {
            code: string;
            message: string;
        };
        ControlSequenceStep: {
            id?: null | string;
            type?: string;
            name?: string;
            /** Format: int32 */
            tagId?: null | number | string;
            /** Format: double */
            value?: number | string;
            confirmExpression?: null | string;
            /** Format: int32 */
            timeoutMs?: number | string;
            /** Format: int32 */
            delayMs?: number | string;
            expression?: null | string;
            next?: null | string;
            then?: null | string;
            else?: null | string;
            branches?: null | string[];
            join?: null | string;
            joinMode?: null | string;
            target?: null | string;
            /** Format: int32 */
            maxIterations?: null | number | string;
            onFailure?: null | string;
            onFailureGoto?: null | string;
            /** Format: double */
            x?: null | number | string;
            /** Format: double */
            y?: null | number | string;
        };
        ControlTextCheckRequest: {
            /** Format: int32 */
            tagId: number | string;
            text: null | string;
        };
        CountCorrectionRequest: {
            /** Format: int32 */
            lineId: number | string;
            /** Format: int32 */
            productId: null | number | string;
            /** Format: int64 */
            periodFrom: number | string;
            /** Format: int64 */
            periodTo: number | string;
            /** Format: double */
            goodDelta: number | string;
            /** Format: double */
            rejectDelta: number | string;
            /** Format: double */
            scrapDelta: number | string;
            reason: string;
        };
        CountCorrectionView: {
            /** Format: int64 */
            id: number | string;
            /** Format: int32 */
            lineId: number | string;
            lineName: null | string;
            /** Format: int32 */
            productId: null | number | string;
            /** Format: int64 */
            periodFrom: number | string;
            /** Format: int64 */
            periodTo: number | string;
            /** Format: double */
            goodDelta: number | string;
            /** Format: double */
            rejectDelta: number | string;
            /** Format: double */
            scrapDelta: number | string;
            reason: string;
            createdBy: string;
            /** Format: int64 */
            createdTs: number | string;
        };
        CounterEventView: {
            /** Format: int64 */
            id: number | string;
            /** Format: int32 */
            lineId: number | string;
            lineName: null | string;
            /** Format: int64 */
            ts: number | string;
            counter: string;
            kind: string;
            /** Format: double */
            prevValue: number | string;
            /** Format: double */
            curValue: number | string;
            /** Format: double */
            delta: number | string;
            note: null | string;
        };
        CounterResetRequest: {
            /** Format: int32 */
            lineId: number | string;
            note: null | string;
            /** Format: int64 */
            ts?: null | number | string;
        };
        CreateKeyRequest: {
            name: string;
            scopes: string[];
            areaIds: null | (number | string)[];
            /** Format: int32 */
            rateLimitPerMinute: null | number | string;
            notes: null | string;
        };
        CSharpScriptCapabilitiesResponse: {
            enabled: boolean;
            /** Format: int32 */
            timeoutMs: number | string;
            /** Format: int32 */
            compileTimeoutMs: number | string;
            /** Format: int32 */
            workerCount: number | string;
            /** @default true */
            licensed: boolean;
            /**
             * Format: int32
             * @default 16384
             */
            maxSourceLength: number | string;
            /**
             * Format: int32
             * @default 64
             */
            maxInputs: number | string;
            /**
             * Format: int32
             * @default 16
             */
            maxWrites: number | string;
            /** @default  */
            policyVersion: string;
            /** @default  */
            executorVersion: string;
            /** @default service-account */
            identityKind: string;
            /** @default false */
            requireRestrictedIdentity: boolean;
            /** @default  */
            workingDirectoryRoot: string;
            authorizedSerialProfiles?: null | string[];
            authorizedWriteTags?: null | (number | string)[];
            deniedTypes?: null | string[];
        };
        CSharpScriptCheckResponse: {
            success: boolean;
            outputNames: string[];
            outputs: {
                [key: string]: number | string;
            };
            writes: {
                [key: string]: number | string;
            };
            diagnostics: string[];
            error: null | string;
            /** Format: double */
            elapsedMs: number | string;
            logs: string[];
            trace: string[];
            spans: components["schemas"]["ScriptDiagnostic"][];
            inputs: components["schemas"]["ScriptPreviewSample"][];
            errorDetail?: null | components["schemas"]["ScriptError"];
        };
        DecisionRequest: {
            comment: null | string;
        };
        DesktopClientHeartbeatRequest: {
            clientId?: null | string;
            machineName?: null | string;
            windowsUser?: null | string;
            appVersion?: null | string;
            webView2Version?: null | string;
            bootId?: null | string;
            targetKind?: null | string;
            /** Format: int32 */
            targetId?: null | number | string;
            targetName?: null | string;
            configScope?: null | string;
            blockedReason?: null | string;
            displays?: null | components["schemas"]["HmiReportedDisplay"][];
        };
        DesktopClientHeartbeatResponse: {
            ok: boolean;
            /** Format: int64 */
            serverTs: number | string;
            node: string;
            haRole: string;
            policy: components["schemas"]["DesktopClientPolicyView"];
            /** Format: int32 */
            heartbeatSeconds: number | string;
        };
        DesktopClientPolicyView: {
            minimumVersion: null | string;
            latestVersion: null | string;
            downloadUrl: null | string;
            updateRequired: boolean;
            updateAvailable: boolean;
        };
        DesktopClientSnapshot: {
            node: string;
            haRole: string;
            /** Format: int32 */
            onlineThresholdSeconds: number | string;
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            online: number | string;
            /** Format: int32 */
            blocked: number | string;
            /** Format: int32 */
            outdated: number | string;
            truncated: boolean;
            policy: components["schemas"]["DesktopClientPolicyView"];
            clients: components["schemas"]["DesktopClientView"][];
        };
        DesktopClientView: {
            clientId: string;
            machineName: string;
            windowsUser: string;
            /** Format: int32 */
            userId: null | number | string;
            userName: null | string;
            targetKind: null | string;
            /** Format: int32 */
            targetId: null | number | string;
            targetName: null | string;
            appVersion: string;
            webView2Version: string;
            configScope: null | string;
            nodeId: string;
            remoteAddress: null | string;
            /** Format: int64 */
            firstSeenTs: number | string;
            /** Format: int64 */
            lastSeenTs: number | string;
            online: boolean;
            blockedReason: null | string;
            conflict: boolean;
            previousMachineName: null | string;
        };
        Device: {
            /** Format: int32 */
            id?: number | string;
            name?: string;
            protocol?: components["schemas"]["ProtocolType"];
            host?: string;
            /** Format: int32 */
            port?: number | string;
            /** Format: uint8 */
            stationNumber?: number | string;
            byteOrder?: components["schemas"]["ByteOrder"];
            /** Format: int32 */
            pollIntervalMs?: number | string;
            /** Format: int32 */
            timeoutMs?: number | string;
            enabled?: boolean;
            critical?: boolean;
            /** Format: int32 */
            gatewayId?: null | number | string;
            /** Format: int32 */
            channelId?: null | number | string;
            /** Format: int32 */
            areaId?: number | string;
            /** Format: int64 */
            disabledSinceTs?: number | string;
            serialPort?: string;
            /** Format: int32 */
            baudRate?: number | string;
            /** Format: int32 */
            dataBits?: number | string;
            parity?: components["schemas"]["SerialParity"];
            stopBits?: components["schemas"]["SerialStopBits"];
            cpu?: components["schemas"]["S7Cpu"];
            /** Format: int16 */
            rack?: number | string;
            /** Format: int16 */
            slot?: number | string;
            opcEndpointUrl?: string;
            opcSecurityMode?: components["schemas"]["OpcSecurityMode"];
            opcSecurityPolicy?: components["schemas"]["OpcSecurityPolicy"];
            opcUserName?: string;
            protocolOptions?: string;
            simulationEnabled?: boolean;
            simulationOptions?: string;
            /** Format: int32 */
            failoverHoldMs?: number | string;
            /** Format: int32 */
            switchbackHoldMs?: number | string;
            acquisitionPaths?: components["schemas"]["DeviceAcquisitionPath"][];
            /** Format: int64 */
            revision?: number | string;
            hasOpcPassword?: boolean;
            /** Format: int32 */
            activeGatewayId?: null | number | string;
            configuredStandby?: boolean;
        };
        DeviceAcquisitionPath: {
            /** Format: int32 */
            id?: number | string;
            /** Format: int32 */
            deviceId?: number | string;
            /** Format: int32 */
            sortOrder?: number | string;
            enabled?: boolean;
            /** Format: int32 */
            gatewayId?: null | number | string;
            /** Format: int32 */
            channelId?: null | number | string;
            host?: null | string;
            /** Format: int32 */
            port?: null | number | string;
            serialPort?: null | string;
            /** Format: int32 */
            baudRate?: null | number | string;
            /** Format: int32 */
            dataBits?: null | number | string;
            parity?: null | components["schemas"]["SerialParity"];
            stopBits?: null | components["schemas"]["SerialStopBits"];
            /** Format: int32 */
            timeoutMs?: null | number | string;
        };
        DeviceAcquisitionPathRequest: {
            path?: null | components["schemas"]["AcquisitionPathKind"];
            /** Format: int32 */
            pathId?: null | number | string;
            reason?: null | string;
        };
        DeviceBusPeerInfo: {
            /** Format: int32 */
            deviceId: number | string;
            name: string;
        };
        /** @enum {unknown} */
        DeviceControlMode: "Remote" | "Local";
        DeviceDeleteBlocker: {
            code: string;
            /** Format: int32 */
            count: number | string;
            categories?: null | string[];
        };
        DeviceDeleteImpact: {
            /** Format: int32 */
            deviceId: number | string;
            name: string;
            /** Format: int32 */
            tagCount: number | string;
            blockers: components["schemas"]["DeviceDeleteBlocker"][];
        };
        DeviceDraftTestRequest: {
            /** Format: int32 */
            id: null | number | string;
            device: components["schemas"]["DeviceRequest"];
            probe?: null | components["schemas"]["DeviceProbeRequest"];
        };
        DeviceEnabledRequest: {
            enabled: boolean;
            /** Format: int64 */
            revision?: null | number | string;
        };
        /**
         * @default None
         * @enum {unknown}
         */
        DeviceErrorCause: "None" | "Communication" | "GatewayQueueFull" | "ConfigurationMismatch" | "Storage" | "Other";
        DeviceModeRequest: {
            mode: components["schemas"]["DeviceControlMode"];
            reason: null | string;
        };
        DevicePathDraft: {
            /**
             * Format: int32
             * @default 0
             */
            id: number | string;
            /**
             * Format: int32
             * @default 1
             */
            sortOrder: number | string;
            /** @default true */
            enabled: boolean;
            /** Format: int32 */
            gatewayId?: null | number | string;
            /** Format: int32 */
            channelId?: null | number | string;
            host?: null | string;
            /** Format: int32 */
            port?: null | number | string;
            serialPort?: null | string;
            /** Format: int32 */
            baudRate?: null | number | string;
            /** Format: int32 */
            dataBits?: null | number | string;
            parity?: null | components["schemas"]["SerialParity"];
            stopBits?: null | components["schemas"]["SerialStopBits"];
            /** Format: int32 */
            timeoutMs?: null | number | string;
        };
        DeviceProbeRequest: {
            area?: null | components["schemas"]["TagArea"];
            /** Format: int32 */
            address?: null | number | string;
            dataType?: null | components["schemas"]["TagDataType"];
            /**
             * Format: int32
             * @default 1
             */
            dbNumber: number | string;
            /**
             * Format: int32
             * @default 0
             */
            bitOffset: number | string;
            /** @default  */
            nodeId: string;
            /**
             * Format: int32
             * @default 0
             */
            textLength: number | string;
        };
        DeviceProbeResult: {
            connected: boolean;
            area?: null | string;
            /** Format: int32 */
            address?: null | number | string;
            dataType?: null | string;
            /** Format: double */
            value?: null | number | string;
            quality?: null | components["schemas"]["TagQuality"];
            message?: null | string;
        };
        DeviceRequest: {
            name: string;
            protocol: components["schemas"]["ProtocolType"];
            host: string;
            /** Format: int32 */
            port: number | string;
            /** Format: uint8 */
            stationNumber: number | string;
            byteOrder: components["schemas"]["ByteOrder"];
            /** Format: int32 */
            pollIntervalMs: number | string;
            /** Format: int32 */
            timeoutMs: number | string;
            enabled: boolean;
            /** @default COM1 */
            serialPort: string;
            /**
             * Format: int32
             * @default 9600
             */
            baudRate: number | string;
            /**
             * Format: int32
             * @default 8
             */
            dataBits: number | string;
            parity?: components["schemas"]["SerialParity"];
            stopBits?: components["schemas"]["SerialStopBits"];
            cpu?: components["schemas"]["S7Cpu"];
            /**
             * Format: int16
             * @default 0
             */
            rack: number | string;
            /**
             * Format: int16
             * @default 1
             */
            slot: number | string;
            /** @default opc.tcp://localhost:4840 */
            opcEndpointUrl: string;
            opcSecurityMode?: components["schemas"]["OpcSecurityMode"];
            opcSecurityPolicy?: components["schemas"]["OpcSecurityPolicy"];
            /** @default  */
            opcUserName: string;
            opcPassword?: null | string;
            /** @default false */
            clearOpcPassword: boolean;
            /** Format: int32 */
            areaId?: null | number | string;
            protocolOptions?: null | string;
            /** @default false */
            simulationEnabled: boolean;
            simulationOptions?: null | string;
            /** Format: int32 */
            channelId?: null | number | string;
            /**
             * Format: int32
             * @default 10000
             */
            failoverHoldMs: number | string;
            /**
             * Format: int32
             * @default 30000
             */
            switchbackHoldMs: number | string;
            acquisitionPaths?: null | components["schemas"]["DevicePathDraft"][];
            /** Format: int64 */
            revision?: null | number | string;
            /** @default false */
            critical: boolean;
        };
        DowntimeConfirmRequest: {
            /** Format: int32 */
            reasonId: number | string;
        };
        DowntimeEventRequest: {
            /** Format: int32 */
            lineId: number | string;
            /** Format: int64 */
            startTs: number | string;
            /** Format: int64 */
            endTs: null | number | string;
            /** Format: int32 */
            reasonId: null | number | string;
            state: components["schemas"]["LineState"];
            note: null | string;
            /** @default true */
            confirmed: boolean;
        };
        DowntimeReasonRequest: {
            code: string;
            name: string;
            /** Format: int32 */
            areaId: null | number | string;
            category: components["schemas"]["OeeLossCategory"];
            isPlanned: boolean;
            enabled: boolean;
            /**
             * Format: int64
             * @default 0
             */
            revision: number | string;
        };
        DutyShift: {
            /** Format: int32 */
            id?: number | string;
            name?: string;
            /** Format: int32 */
            startMinute?: number | string;
            /** Format: int32 */
            endMinute?: number | string;
            /** Format: int32 */
            days?: number | string;
            enabled?: boolean;
        };
        DutyShiftRequest: {
            name: string;
            /** Format: int32 */
            startMinute: number | string;
            /** Format: int32 */
            endMinute: number | string;
            /** Format: int32 */
            days: number | string;
            enabled: boolean;
        };
        EnableKeyRequest: {
            enabled: boolean;
        };
        ExternalCommandRequest: {
            /** Format: int32 */
            tagId: number | string;
            /**
             * Format: double
             * @default 0
             */
            value: number | string;
            /** Format: uuid */
            requestId?: null | string;
            /** @default false */
            confirmed: boolean;
            text?: null | string;
        };
        ExternalCommandView: {
            success: boolean;
            message: string;
            /** Format: double */
            readBack: null | number | string;
            /** Format: uuid */
            commandId: null | string;
            outcome: null | components["schemas"]["GatewayCommandOutcome"];
            pending: boolean;
            /** Format: uuid */
            approvalId: null | string;
            refusals: null | string[];
        };
        ExternalHealthView: {
            status: string;
            active: boolean;
            /** Format: date-time */
            utc: string;
        };
        ExternalHistoryView: {
            resolution: string;
            downsampled: boolean;
            /** Format: int32 */
            pointLimit: number | string;
            series: components["schemas"]["HistorySeries"][];
        };
        ExternalTagView: {
            /** Format: int32 */
            id: number | string;
            name: string;
            /** Format: int32 */
            deviceId: null | number | string;
            kind: components["schemas"]["TagKind"];
            dataType: components["schemas"]["TagDataType"];
            writable: boolean;
            unit: null | string;
            description: null | string;
            area: string;
            /** Format: int32 */
            address: number | string;
        };
        ExternalValueView: {
            /** Format: int32 */
            tagId: number | string;
            /** Format: double */
            value: number | string;
            quality: string;
            /** Format: int64 */
            ts: number | string;
            /** Format: int64 */
            sourceTs: null | number | string;
            error: null | string;
            text?: null | string;
            /** @default false */
            simulated: boolean;
            /** @default false */
            stale: boolean;
        };
        FieldCheckRequest: {
            /** Format: int32 */
            stepIndex: number | string;
            resolution: string;
            note: null | string;
        };
        FieldCheckResponse: {
            ok: boolean;
            recorded: boolean;
            message?: null | string;
        };
        GatewayAssignmentRequest: {
            /** Format: int32 */
            gatewayId: null | number | string;
            /** Format: int32 */
            expectedGatewayId?: null | number | string;
            /** Format: int64 */
            expectedDisabledSinceTs?: null | number | string;
        };
        GatewayBatchTraceInfo: {
            /** Format: int32 */
            gatewayId: number | string;
            /** Format: uuid */
            streamId: string;
            /** Format: int64 */
            sequence: number | string;
            /** Format: int32 */
            deviceId: number | string;
            /** Format: int32 */
            payloadBytes: number | string;
            /** Format: int64 */
            submittedTs: number | string;
            /** Format: int64 */
            receivedTs: number | string;
            /** Format: int64 */
            historyCompletedTs: null | number | string;
            /** Format: int64 */
            deadLetteredTs: null | number | string;
            failure: null | string;
        };
        GatewayCommandJournalStatus: {
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            unreported: number | string;
            /** Format: int32 */
            limit: number | string;
        };
        /** @enum {unknown} */
        GatewayCommandOutcome: "Confirmed" | "Failed" | "NotSent" | "Unknown" | null;
        GatewayCommandReceipt: {
            /** Format: uuid */
            commandId: string;
            /** Format: uuid */
            streamId: string;
            executionToken: null | string;
            result: components["schemas"]["GatewayCommandResult"];
        };
        GatewayCommandResult: {
            outcome: components["schemas"]["GatewayCommandOutcome"];
            message: string;
            /** Format: double */
            readBack?: null | number | string;
            readBackText?: null | string;
        };
        GatewayCreateRequest: {
            name: string;
        };
        GatewayEngineeringReply: {
            /** Format: uuid */
            id: string;
            /** Format: int32 */
            statusCode: number | string;
            data: null | components["schemas"]["JsonElement"];
            error: null | string;
        };
        GatewayFacet: {
            ok: boolean;
            detail?: null | string;
        };
        GatewayHeartbeat: {
            appliedRevision: null | string;
            /** Format: int64 */
            pendingBatches: number | string;
            /** Format: int64 */
            pendingBytes: number | string;
            /** Format: int64 */
            oldestPendingTs: null | number | string;
            error: null | string;
            devices?: null | components["schemas"]["CollectorDeviceStatus"][];
            capabilities?: null | string[];
            storage?: null | components["schemas"]["GatewayStorageReport"];
            health?: null | components["schemas"]["GatewayHostHealth"];
        };
        GatewayHello: {
            /** Format: int32 */
            version: number | string;
            /** Format: uuid */
            instanceId: string;
            /** Format: uuid */
            streamId: string;
            agentVersion: string;
            capabilities?: null | string[];
        };
        GatewayHostHealth: {
            processAlive: components["schemas"]["GatewayFacet"];
            configurationUsable: components["schemas"]["GatewayFacet"];
            acquisitionValid: components["schemas"]["GatewayFacet"];
            uploadSmooth: components["schemas"]["GatewayFacet"];
            commandDispatchAllowed: components["schemas"]["GatewayFacet"];
            /** Format: int64 */
            observedTs: number | string;
        };
        GatewayImpactDevice: {
            /** Format: int32 */
            id: number | string;
            name: string;
            critical: boolean;
            primary: boolean;
            standbyConfigured: boolean;
            takenOver: boolean;
        };
        GatewayImpactInfo: {
            /** Format: int32 */
            gatewayId: number | string;
            name: string;
            enabled: boolean;
            connected: boolean;
            reported: boolean;
            /** Format: int64 */
            lastSeenTs: number | string;
            /** Format: int64 */
            pendingBatches: number | string;
            /** Format: int64 */
            pendingBytes: number | string;
            /** Format: int64 */
            oldestPendingTs: null | number | string;
            devices: components["schemas"]["GatewayImpactDevice"][];
        };
        GatewayPauseInterval: {
            /** Format: int64 */
            id: number | string;
            /** Format: int64 */
            startTs: number | string;
            /** Format: int64 */
            resumedFirstSampleTs: null | number | string;
            reason: string;
            /** Format: int64 */
            pendingBytesAtStart: number | string;
            /** Format: int64 */
            pendingBatchesAtStart: number | string;
        };
        GatewayStorageReport: {
            level: string;
            /** Format: int64 */
            pendingBatches: number | string;
            /** Format: int64 */
            pendingBytes: number | string;
            /** Format: int64 */
            maxPendingBytes: number | string;
            /** Format: double */
            queueUsageRatio: number | string;
            /** Format: int64 */
            oldestPendingTs: null | number | string;
            /** Format: int64 */
            oldestPendingAgeMs: null | number | string;
            /** Format: int64 */
            diskFreeBytes: number | string;
            /** Format: int64 */
            diskTotalBytes: number | string;
            /** Format: int64 */
            diskReserveBytes: number | string;
            /** Format: double */
            netBytesPerSecond: number | string;
            /** Format: int64 */
            estimatedOfflineSeconds: null | number | string;
            limitSource: null | string;
            /** Format: int64 */
            windowSeconds: number | string;
            /** Format: int64 */
            windowAddedBytes: number | string;
            /** Format: int64 */
            windowAcknowledgedBytes: number | string;
            reasons: string[];
            activePause: null | components["schemas"]["GatewayPauseInterval"];
            recentPauses: components["schemas"]["GatewayPauseInterval"][];
            /** Format: int32 */
            pauseCount: number | string;
            /** Format: int64 */
            pausedTotalMs: number | string;
            commandJournal: components["schemas"]["GatewayCommandJournalStatus"];
            /** Format: int64 */
            updatedTs: number | string;
        };
        GatewayUpdateRequest: {
            name: string;
            enabled: boolean;
        };
        GeneratedWorkOrder: {
            /** Format: int32 */
            orderId: number | string;
            reused: boolean;
        };
        HaActionRequest: {
            reason: null | string;
            /** @default false */
            force: boolean;
        };
        HaControlPermissionFacet: {
            allowed: boolean;
            reason: string;
            primary: boolean;
            runtimeSessionsTrusted: boolean;
            runtimeCaughtUp: boolean;
            historyCaughtUp: boolean;
            /** Format: int64 */
            generation: number | string;
        };
        HaEvent: {
            /** Format: int64 */
            ts: number | string;
            kind: string;
            message: string;
            /** Format: int64 */
            term: number | string;
            actor?: null | string;
        };
        HaForwardRequest: {
            actor: string;
            reason: string;
        };
        HaHandoverRequest: {
            from: string;
            /** Format: int64 */
            term: number | string;
            actor: string;
            reason: string;
        };
        HaHostQualification: {
            qualified: boolean;
            state: string;
            reason: string;
            leaseHeld: boolean;
            /** Format: int64 */
            leaseExpiresTs: number | string;
            /** Format: int64 */
            term: number | string;
            witnessAvailable: null | boolean;
            witnessError: null | string;
        };
        HaLease: {
            holder: string;
            /** Format: int64 */
            term: number | string;
            /** Format: int64 */
            expiresTs: number | string;
            handoverTo?: null | string;
        };
        HandoverAcceptRequest: {
            /** Format: int64 */
            version: number | string;
            note: null | string;
        };
        HandoverChecklist: {
            /** Format: int64 */
            generatedTs: number | string;
            /** Format: int64 */
            fromTs: number | string;
            /** Format: int64 */
            cutoffTs: number | string;
            /** Format: int32 */
            areaId: null | number | string;
            items: components["schemas"]["HandoverChecklistItem"][];
            sources: components["schemas"]["HandoverChecklistSource"][];
            /** Format: int32 */
            total?: number | string;
            truncated?: boolean;
        };
        HandoverChecklistItem: {
            key: string;
            category: string;
            sourceType: string;
            sourceId: string;
            title: string;
            originalEvent: string;
            linkPath: string;
            owner: string;
            /** Format: int64 */
            dueTs: number | string;
            /** Format: int64 */
            eventTs: number | string;
            eventId?: null | string;
            /** Format: int32 */
            areaId?: null | number | string;
            deviceName?: null | string;
        };
        HandoverChecklistSource: {
            key: string;
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            returned: number | string;
            truncated: boolean;
            error: null | string;
        };
        HandoverDiagnosisDraftRequest: {
            source: null | string;
            /** Format: int32 */
            lineId?: null | number | string;
            /** Format: int32 */
            areaId?: null | number | string;
            /** Format: int32 */
            shiftId?: null | number | string;
            /** Format: int64 */
            at?: null | number | string;
            /** Format: int32 */
            top?: null | number | string;
            /** Format: int32 */
            alarmId?: null | number | string;
            /** Format: int32 */
            windowMinutes?: null | number | string;
            sn?: null | string;
            /** Format: int32 */
            jobId?: null | number | string;
            /** Format: int64 */
            from?: null | number | string;
            /** Format: int64 */
            to?: null | number | string;
            handoverBy?: null | string;
            shiftName?: null | string;
            areaName?: null | string;
        };
        HandoverDraftRequest: {
            /** Format: int32 */
            id: null | number | string;
            /** Format: int64 */
            version: null | number | string;
            shiftName: null | string;
            /** Format: int32 */
            areaId: null | number | string;
            areaName: null | string;
            handoverBy: null | string;
            draftJson: null | string;
        };
        HandoverFollowUpCloseRequest: {
            note: null | string;
        };
        HandoverFollowUpRequest: {
            /** Format: int32 */
            id: null | number | string;
            sourceType: null | string;
            sourceId: null | string;
            title: null | string;
            linkPath: null | string;
            owner: null | string;
            nextCheck: null | string;
            /** Format: int64 */
            reviewDueTs: null | number | string;
            /** Format: int32 */
            originHandoverId: null | number | string;
        };
        HandoverFollowUpView: {
            /** Format: int32 */
            id: number | string;
            sourceType: string;
            sourceId: string;
            title: string;
            linkPath: string;
            owner: string;
            nextCheck: string;
            /** Format: int64 */
            reviewDueTs: null | number | string;
            status: string;
            /** Format: int32 */
            originHandoverId: null | number | string;
            createdBy: string;
            /** Format: int64 */
            createdTs: number | string;
            updatedBy: string;
            /** Format: int64 */
            updatedTs: number | string;
            /** Format: int64 */
            closedTs: null | number | string;
            closedBy: null | string;
            closeNote: null | string;
        };
        HandoverRecordView: {
            /** Format: int32 */
            id: number | string;
            /** Format: int64 */
            version: number | string;
            status: string;
            shiftName: string;
            /** Format: int32 */
            areaId: null | number | string;
            areaName: string;
            handoverBy: string;
            createdBy: string;
            /** Format: int64 */
            createdTs: number | string;
            /** Format: int64 */
            updatedTs: number | string;
            updatedBy: string;
            /** Format: int64 */
            cutoffTs: null | number | string;
            /** Format: int64 */
            submittedTs: null | number | string;
            draftJson: string;
            snapshotJson: string;
            /** Format: int64 */
            acceptedTs: null | number | string;
            acceptedBy: null | string;
            /** Format: int64 */
            acceptedVersion: null | number | string;
            acceptNote: null | string;
            /** @default {} */
            checklistJson: string;
            acceptedSnapshotJson?: null | string;
        };
        HandoverStateView: {
            draft: null | components["schemas"]["HandoverRecordView"];
            latest: null | components["schemas"]["HandoverRecordView"];
            followUps: components["schemas"]["HandoverFollowUpView"][];
            /** Format: int64 */
            serverTs: number | string;
        };
        HandoverSubmitRequest: {
            /** Format: int64 */
            version: number | string;
            shiftName: null | string;
            /** Format: int32 */
            areaId: null | number | string;
            areaName: null | string;
            handoverBy: null | string;
            /** Format: int64 */
            cutoffTs: null | number | string;
            snapshotJson: null | string;
        };
        HaPeerStatus: {
            nodeId: string;
            role: string;
            /** Format: int64 */
            term: number | string;
            selfUrl: null | string;
            /** Format: int64 */
            ts: number | string;
        };
        HaPendingFacet: {
            /** Format: int32 */
            unknownCommands: number | string;
            /** Format: int32 */
            verifiedCommands: number | string;
            /** Format: int32 */
            interruptedSequences: number | string;
            /** Format: int32 */
            interruptedRecipes: number | string;
            /** Format: int32 */
            interruptedBatches: number | string;
            /** Format: int32 */
            unreleasedMomentary: number | string;
        };
        HaPreflightCheck: {
            code: string;
            category: string;
            ok: boolean;
            blocking: boolean;
            message: string;
        };
        HaPreflightReport: {
            enabled: boolean;
            ready: boolean;
            production: boolean;
            /** Format: int64 */
            checkedTs: number | string;
            checks: components["schemas"]["HaPreflightCheck"][];
        };
        HaReplicationLagFacet: {
            /** Format: int64 */
            configSyncTs: number | string;
            /** Format: int64 */
            historySyncTs: number | string;
            /** Format: int64 */
            runtimeSyncTs: number | string;
            /** Format: int64 */
            configAgeMs: null | number | string;
            /** Format: int64 */
            historyAgeMs: null | number | string;
            /** Format: int64 */
            runtimeAgeMs: null | number | string;
            /** Format: int64 */
            historyRowsBehind: number | string;
            /** Format: int64 */
            runtimeRowsBehind: number | string;
            /** Format: int32 */
            historyLagStreak: number | string;
            /** Format: int32 */
            runtimeLagStreak: number | string;
            runtimeLagTables: string[];
            /** Format: int64 */
            configApplied: number | string;
            /** Format: int64 */
            historyRowsApplied: number | string;
            /** Format: int64 */
            runtimeRowsApplied: number | string;
            /** Format: int64 */
            peerSpoolApproxCount: number | string;
            /** Format: int64 */
            peerSpoolBytes: number | string;
            lastError: null | string;
        };
        HaStatus: {
            enabled: boolean;
            nodeId: string;
            role: string;
            /** Format: int64 */
            term: number | string;
            /** Format: int64 */
            generation: number | string;
            selfUrl: null | string;
            peerUrl: null | string;
            peer: null | components["schemas"]["HaPeerStatus"];
            /** Format: int64 */
            peerSeenTs: number | string;
            witness: null | string;
            lease: null | components["schemas"]["HaLease"];
            witnessError: null | string;
            autoFailover: boolean;
            /** Format: int64 */
            promotedTs: number | string;
            /** Format: int64 */
            configSyncTs: number | string;
            /** Format: int64 */
            historySyncTs: number | string;
            /** Format: int64 */
            historyRowsBehind: number | string;
            /** Format: int64 */
            configApplied: number | string;
            /** Format: int64 */
            historyRowsApplied: number | string;
            /** Format: int64 */
            runtimeSyncTs: number | string;
            /** Format: int64 */
            runtimeRowsApplied: number | string;
            replicationError: null | string;
            /** Format: int64 */
            switchovers: number | string;
            events: components["schemas"]["HaEvent"][];
            /**
             * Format: int64
             * @default 0
             */
            runtimeRowsBehind: number | string;
            /**
             * Format: int64
             * @default 0
             */
            peerSpoolBytes: number | string;
            /**
             * Format: int64
             * @default 0
             */
            peerSpoolApproxCount: number | string;
            /** @default true */
            runtimeSessionsTrusted: boolean;
            qualification?: null | components["schemas"]["HaHostQualification"];
            control?: null | components["schemas"]["HaControlPermissionFacet"];
            replication?: null | components["schemas"]["HaReplicationLagFacet"];
            pending?: null | components["schemas"]["HaPendingFacet"];
            historyBacklog?: null | components["schemas"]["HaUnreplayedHistoryFacet"];
            takeovers?: null | components["schemas"]["HaTakeoverRecord"][];
        };
        HaTakeoverRecord: {
            id?: string;
            /** Format: int64 */
            ts?: number | string;
            nodeId?: string;
            /** Format: int64 */
            term?: number | string;
            reasonKind?: string;
            reason?: string;
            actor?: null | string;
            /** Format: int64 */
            lastConfigSyncTs?: number | string;
            /** Format: int64 */
            lastHistorySyncTs?: number | string;
            /** Format: int64 */
            lastRuntimeSyncTs?: number | string;
            /** Format: int64 */
            historyRowsBehind?: number | string;
            /** Format: int64 */
            runtimeRowsBehind?: number | string;
            configSha?: null | string;
            syncCursors?: {
                [key: string]: number | string;
            };
            /** Format: int64 */
            runtimeWatermarkAtTakeover?: number | string;
            /** Format: int64 */
            recoveryFromTs?: null | number | string;
            /** Format: int64 */
            recoveryMs?: null | number | string;
            /** Format: int64 */
            lastPeerContactTs?: null | number | string;
            /** Format: int64 */
            gapFromTs?: null | number | string;
            /** Format: int64 */
            gapToTs?: null | number | string;
            /** Format: int64 */
            firstWriteTs?: null | number | string;
            firstWriteTable?: null | string;
            /** Format: int64 */
            firstWriteWatermark?: null | number | string;
        };
        HaUnreplayedHistoryFacet: {
            /** Format: int64 */
            spoolApproxCount: number | string;
            /** Format: int64 */
            spoolBytes: number | string;
            /** Format: int32 */
            spoolSegments: number | string;
            /** Format: int64 */
            spoolFrom: null | number | string;
            /** Format: int64 */
            spoolTo: null | number | string;
            /** Format: int32 */
            lossWindows: number | string;
            /** Format: int64 */
            lossOldestFrom: null | number | string;
        };
        HaVerifyCommandRequest: {
            result: null | string;
            note: null | string;
        };
        HaVerifyCommandResponse: {
            /** Format: uuid */
            commandId: string;
            result: string;
            note: string;
            /** Format: int64 */
            verifiedTs: number | string;
            verifiedBy: string;
            /** Format: int32 */
            pendingUnknownCommands: number | string;
            /** Format: int32 */
            verifiedCommands: number | string;
        };
        HistoryAnalysisResult: {
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            resolution: string;
            tags: components["schemas"]["HistoryTagAnalysis"][];
            gaps?: null | components["schemas"]["HistoryGap"][];
            holds?: null | components["schemas"]["HistoryHoldEvidence"][];
        };
        HistoryGap: {
            /** Format: int32 */
            tagId: null | number | string;
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            kind: components["schemas"]["HistoryGapKind"];
            detail?: null | string;
        };
        /** @enum {unknown} */
        HistoryGapKind: "BadQuality" | "Missing" | "Rejected" | "SpoolDropped" | "Simulated" | "Disconnected" | "Quarantined";
        HistoryHoldEvidence: {
            /** Format: int32 */
            tagId: number | string;
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            /** Format: double */
            value: number | string;
            /** Format: int64 */
            sampleTs: number | string;
            archiveMode: string;
        };
        HistoryPoint: {
            /** Format: int64 */
            ts: number | string;
            /** Format: double */
            value: number | string;
            quality: components["schemas"]["TagQuality"];
            text?: null | string;
            /** @default false */
            simulated: boolean;
        };
        HistoryQualityInterval: {
            quality: components["schemas"]["TagQuality"];
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            /** @default false */
            simulated: boolean;
        };
        HistoryQuarantineDetail: {
            record: components["schemas"]["HistoryQuarantineRecord"];
            rawContent: string;
        };
        HistoryQuarantineList: {
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            pending: number | string;
            /** Format: int32 */
            reimported: number | string;
            items: components["schemas"]["HistoryQuarantineSummary"][];
        };
        HistoryQuarantineRecord: {
            id: string;
            sourceFile: string;
            /** Format: int64 */
            sourceOffset: number | string;
            /** Format: int32 */
            lineNumber: number | string;
            /** Format: int32 */
            lineCount: number | string;
            /** Format: int64 */
            discoveredAt: number | string;
            errorType: string;
            errorDetail: null | string;
            rawContent: string;
            /** Format: int64 */
            timeFrom: null | number | string;
            /** Format: int64 */
            timeTo: null | number | string;
            tagIds: (number | string)[];
            repairable: boolean;
            repairHint: null | string;
            /** Format: int64 */
            missingSamples: null | number | string;
            recoveryStatus: string;
            /** @default  */
            payloadFile: string;
            /** @default  */
            metadataFile: string;
            /** Format: int64 */
            reimportedAt?: null | number | string;
            reimportedBy?: null | string;
            /** Format: int64 */
            importedSamples?: null | number | string;
            note?: null | string;
        };
        HistoryQuarantineReimportResult: {
            ok: boolean;
            record: null | components["schemas"]["HistoryQuarantineRecord"];
            validation: components["schemas"]["HistoryQuarantineValidationResult"];
            message: string;
        };
        HistoryQuarantineRepairRequest: {
            content: null | string;
            note: null | string;
        };
        HistoryQuarantineSummary: {
            id: string;
            sourceFile: string;
            /** Format: int64 */
            sourceOffset: number | string;
            /** Format: int32 */
            lineNumber: number | string;
            /** Format: int32 */
            lineCount: number | string;
            /** Format: int64 */
            discoveredAt: number | string;
            errorType: string;
            /** Format: int64 */
            timeFrom: null | number | string;
            /** Format: int64 */
            timeTo: null | number | string;
            tagIds: (number | string)[];
            repairable: boolean;
            repairHint: null | string;
            /** Format: int64 */
            missingSamples: null | number | string;
            recoveryStatus: string;
            payloadFile: string;
            /** Format: int64 */
            rawBytes: number | string;
            /** Format: int64 */
            reimportedAt: null | number | string;
            reimportedBy: null | string;
            /** Format: int64 */
            importedSamples: null | number | string;
            note: null | string;
        };
        HistoryQuarantineValidationResult: {
            valid: boolean;
            /** Format: int32 */
            lineCount: number | string;
            /** Format: int32 */
            sampleCount: number | string;
            tagIds: (number | string)[];
            /** Format: int64 */
            timeFrom: null | number | string;
            /** Format: int64 */
            timeTo: null | number | string;
            errors: string[];
        };
        HistoryRangeResponse: {
            resolution: string;
            downsampled: boolean;
            /** Format: int32 */
            pointLimit: number | string;
            series: components["schemas"]["HistorySeries"][];
            gaps: components["schemas"]["HistoryGap"][];
            holds?: null | components["schemas"]["HistoryHoldEvidence"][];
        };
        HistoryReconcileBucket: {
            /** Format: int32 */
            tagId: number | string;
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            /** Format: int32 */
            rawCount: number | string;
            /** Format: int32 */
            rawBadCount: number | string;
            /** Format: int32 */
            rawSimulatedCount: number | string;
            /** Format: double */
            rawAvg: null | number | string;
            /** Format: double */
            rawMin: null | number | string;
            /** Format: double */
            rawMax: null | number | string;
            /** Format: int32 */
            aggregateCount: null | number | string;
            /** Format: int32 */
            aggregateBadCount: null | number | string;
            /** Format: int32 */
            aggregateSimulatedCount: null | number | string;
            /** Format: double */
            aggregateAvg: null | number | string;
            /** Format: double */
            aggregateMin: null | number | string;
            /** Format: double */
            aggregateMax: null | number | string;
            matched: boolean;
            issue: null | string;
        };
        HistoryReconcileReport: {
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            resolution: string;
            /** Format: int32 */
            checked: number | string;
            /** Format: int32 */
            mismatches: number | string;
            buckets: components["schemas"]["HistoryReconcileBucket"][];
            note: string;
        };
        HistorySeries: {
            /** Format: int32 */
            tagId?: number | string;
            points?: components["schemas"]["HistoryPoint"][];
        };
        HistorySnapshotItem: {
            /** Format: int32 */
            tagId: number | string;
            /** Format: double */
            value: null | number | string;
            quality: null | components["schemas"]["TagQuality"];
            /** Format: int64 */
            sourceTs: null | number | string;
            error: null | string;
            text?: null | string;
            /** @default false */
            simulated: boolean;
        };
        HistorySnapshotResponse: {
            /** Format: int64 */
            ts: number | string;
            /** Format: int32 */
            found: number | string;
            items: components["schemas"]["HistorySnapshotItem"][];
        };
        HistoryTagAnalysis: {
            /** Format: int32 */
            tagId: number | string;
            /** Format: int32 */
            samples: number | string;
            /** Format: int32 */
            goodSamples: number | string;
            /** Format: int64 */
            spanMs: number | string;
            /** Format: int64 */
            goodMs: number | string;
            /** Format: double */
            coverage: number | string;
            /** Format: double */
            timeWeightedAvg: null | number | string;
            /** Format: double */
            min: null | number | string;
            /** Format: double */
            max: null | number | string;
            /** Format: double */
            integralHours: number | string;
            quality: components["schemas"]["HistoryQualityInterval"][];
            qualityTruncated: boolean;
            /**
             * Format: int64
             * @default 0
             */
            simulatedMs: number | string;
            /** Format: double */
            stdDev?: null | number | string;
            /** Format: double */
            slopePerHour?: null | number | string;
            /** Format: double */
            maxRatePerMinute?: null | number | string;
        };
        HmiLayoutDeleteImpactStation: {
            /** Format: int32 */
            id: number | string;
            name: string;
            /** Format: int64 */
            updatedTs: number | string;
            allowControl: boolean;
        };
        HmiLayoutDeleteImpactView: {
            /** Format: int32 */
            layoutId: number | string;
            /** Format: int32 */
            revision: number | string;
            workstations: components["schemas"]["HmiLayoutDeleteImpactStation"][];
        };
        HmiLayoutDocument: {
            monitors?: components["schemas"]["HmiMonitor"][];
        };
        HmiLayoutManifest: {
            /** Format: int32 */
            schemaVersion: number | string;
            /** Format: int64 */
            generatedTs: number | string;
            fingerprint: string;
            layout: components["schemas"]["HmiManifestLayout"];
            screens: components["schemas"]["HmiManifestScreen"][];
            library: components["schemas"]["HmiManifestLibraryItem"][];
            boundObjects: components["schemas"]["HmiManifestBoundObjects"];
            issues: string[];
            counts: components["schemas"]["HmiManifestCounts"];
        };
        HmiLayoutMetaView: {
            /** Format: int32 */
            id: number | string;
            name: null | string;
            /** Format: int32 */
            revision: null | number | string;
            /** Format: int64 */
            publishedTs: null | number | string;
        };
        HmiLayoutPublishRequest: {
            /** Format: int32 */
            revision: number | string;
            note: string;
        };
        HmiLayoutRequest: {
            name: string;
            document: components["schemas"]["HmiLayoutDocument"];
            /**
             * Format: int32
             * @default 0
             */
            revision: number | string;
        };
        HmiLayoutRollbackRequest: {
            /** Format: int32 */
            revision: number | string;
            /** Format: int32 */
            targetRevision: number | string;
            note: string;
        };
        HmiLibraryPublishRequest: {
            /** Format: int32 */
            revision: number | string;
            changeNote: null | string;
        };
        HmiLibraryRequest: {
            key: string;
            name: string;
            category: null | string;
            kind: string;
            svg: null | string;
            document: null | components["schemas"]["ScreenDocument"];
            placeholders: null | string[];
            /** Format: double */
            width: number | string;
            /** Format: double */
            height: number | string;
            /**
             * Format: int32
             * @default 0
             */
            revision: number | string;
        };
        HmiLibraryRestoreRequest: {
            /** Format: int32 */
            revision: number | string;
        };
        HmiLibraryUpgradeImpact: {
            item: components["schemas"]["HmiLibraryUpgradeItem"];
            screens: components["schemas"]["HmiLibraryUpgradeScreen"][];
            templates: components["schemas"]["HmiLibraryUpgradeTemplate"][];
            layouts: string[];
            workstations: string[];
            summary: components["schemas"]["HmiLibraryUpgradeSummary"];
            issues: string[];
        };
        HmiLibraryUpgradeItem: {
            /** Format: int32 */
            id: number | string;
            key: string;
            name: string;
            kind: string;
            /** Format: int32 */
            latestVersion: number | string;
            /** Format: int32 */
            publishedVersion: number | string;
            hasUnpublishedChanges: boolean;
            /** Format: int32 */
            targetVersion: null | number | string;
            targetSource: string;
            checksum: string;
        };
        HmiLibraryUpgradePreview: {
            /** Format: int32 */
            itemId: number | string;
            itemKey: string;
            itemKind: string;
            /** Format: int32 */
            targetVersion: null | number | string;
            /** Format: int32 */
            screenId: number | string;
            name: string;
            /** Format: int32 */
            publishedRevision: null | number | string;
            fromDraft: boolean;
            document: null | components["schemas"]["ScreenDocument"];
            issues: components["schemas"]["ScreenIssue"][];
        };
        HmiLibraryUpgradeScreen: {
            /** Format: int32 */
            id: number | string;
            name: string;
            /** Format: int32 */
            publishedRevision: null | number | string;
            published: boolean;
            draftAffected: boolean;
            publishedAffected: boolean;
            indirect: boolean;
            viaTemplates: string[];
            /** Format: int32 */
            currentVersion: null | number | string;
            /** Format: int32 */
            targetVersion: null | number | string;
            change: string;
            status: string;
            layouts: string[];
            workstations: string[];
        };
        HmiLibraryUpgradeSummary: {
            /** Format: int32 */
            affectedScreens: number | string;
            /** Format: int32 */
            publishedScreens: number | string;
            /** Format: int32 */
            draftOnlyScreens: number | string;
            /** Format: int32 */
            upgradeAvailable: number | string;
            /** Format: int32 */
            upToDate: number | string;
            /** Format: int32 */
            requiresRepublish: number | string;
            /** Format: int32 */
            templates: number | string;
            /** Format: int32 */
            layouts: number | string;
            /** Format: int32 */
            workstations: number | string;
        };
        HmiLibraryUpgradeTemplate: {
            key: string;
            name: string;
            /** Format: int32 */
            version: null | number | string;
            referencesSymbol: boolean;
            screens: string[];
        };
        HmiManifestArea: {
            /** Format: int32 */
            id: number | string;
            name: null | string;
            /** Format: int64 */
            revision: number | string;
            exists: boolean;
        };
        HmiManifestBoundObjects: {
            tags: components["schemas"]["HmiManifestTag"][];
            devices: components["schemas"]["HmiManifestDevice"][];
            areas: components["schemas"]["HmiManifestArea"][];
        };
        HmiManifestCounts: {
            /** Format: int32 */
            screens: number | string;
            /** Format: int32 */
            symbols: number | string;
            /** Format: int32 */
            templates: number | string;
            /** Format: int32 */
            tags: number | string;
            /** Format: int32 */
            devices: number | string;
            /** Format: int32 */
            areas: number | string;
        };
        HmiManifestDevice: {
            /** Format: int32 */
            id: number | string;
            name: null | string;
            protocol: null | string;
            /** Format: int32 */
            areaId: null | number | string;
            /** Format: int64 */
            revision: number | string;
            checksum: null | string;
            exists: boolean;
        };
        HmiManifestLayout: {
            /** Format: int32 */
            id: number | string;
            name: string;
            /** Format: int32 */
            revision: number | string;
            documentChecksum: string;
            /** Format: int32 */
            monitorCount: number | string;
        };
        HmiManifestLibraryItem: {
            kind: string;
            key: string;
            name: null | string;
            /** Format: int32 */
            version: null | number | string;
            checksum: null | string;
            screenIds: (number | string)[];
        };
        HmiManifestScreen: {
            /** Format: int32 */
            id: number | string;
            name: string;
            /** Format: int32 */
            publishedRevision: null | number | string;
            published: boolean;
            checksum: null | string;
            symbols: components["schemas"]["HmiManifestScreenSymbol"][];
            templates: components["schemas"]["HmiManifestScreenTemplate"][];
            tagIds: (number | string)[];
        };
        HmiManifestScreenSymbol: {
            key: string;
            name: null | string;
            /** Format: int32 */
            version: null | number | string;
            frozenChecksum: null | string;
            /** Format: int32 */
            publishedVersion: null | number | string;
            upToDate: boolean;
        };
        HmiManifestScreenTemplate: {
            key: string;
            name: null | string;
            /** Format: int32 */
            version: number | string;
            checksum: null | string;
            /** Format: int32 */
            publishedVersion: null | number | string;
            upToDate: boolean;
        };
        HmiManifestTag: {
            /** Format: int32 */
            id: number | string;
            name: null | string;
            /** Format: int32 */
            deviceId: null | number | string;
            deviceName: null | string;
            /** Format: int32 */
            areaId: null | number | string;
            kind: null | string;
            writable: boolean;
            /** Format: int64 */
            revision: number | string;
            checksum: null | string;
            exists: boolean;
        };
        HmiMonitor: {
            name?: string;
            /** Format: int32 */
            columns?: number | string;
            /** Format: int32 */
            rows?: number | string;
            /** Format: int32 */
            previewWidth?: null | number | string;
            /** Format: int32 */
            previewHeight?: null | number | string;
            regions?: components["schemas"]["HmiRegion"][];
        };
        HmiMonitorMapping: {
            /** Format: int32 */
            logicalIndex?: number | string;
            deviceName?: null | string;
            label?: null | string;
        };
        HmiRegion: {
            id?: string;
            kind?: string;
            /** Format: int32 */
            screenId?: null | number | string;
            /** Format: int32 */
            alarmAreaId?: null | number | string;
            /** Format: int32 */
            alarmDeviceId?: null | number | string;
            /** Format: int32 */
            alarmScreenId?: null | number | string;
            title?: null | string;
            /** Format: int32 */
            row?: number | string;
            /** Format: int32 */
            col?: number | string;
            /** Format: int32 */
            rowSpan?: number | string;
            /** Format: int32 */
            colSpan?: number | string;
        };
        HmiReportedDisplay: {
            deviceName?: string;
            /** Format: int32 */
            x?: number | string;
            /** Format: int32 */
            y?: number | string;
            /** Format: int32 */
            width?: number | string;
            /** Format: int32 */
            height?: number | string;
            primary?: boolean;
        };
        HmiWorkstationRequest: {
            name: string;
            description: null | string;
            /** Format: int32 */
            layoutId: null | number | string;
            /** @default true */
            allowControl: boolean;
            /** Format: int64 */
            expectedUpdatedTs?: null | number | string;
        };
        HttpValidationProblemDetails: {
            type?: null | string;
            title?: null | string;
            /** Format: int32 */
            status?: null | number | string;
            detail?: null | string;
            instance?: null | string;
            errors?: {
                [key: string]: string[];
            };
        };
        /** Format: binary */
        IFormFile: string;
        ImportResult: {
            /** Format: int32 */
            created: number | string;
            /** Format: int32 */
            updated: number | string;
            /** Format: int32 */
            skipped: number | string;
            errors: string[];
            /**
             * Format: int32
             * @default 0
             */
            conflicts: number | string;
        };
        IndustryPackAttachment: {
            key?: string;
            name?: string;
            kind?: string;
            mediaType?: string;
            sha256?: string;
            content?: string;
            file?: null | string;
        };
        IndustryPackDependency: {
            packId?: string;
            version?: string;
        };
        IndustryPackManifest: {
            /** Format: int32 */
            format?: number | string;
            packId?: string;
            name?: string;
            version?: string;
            /** Format: int32 */
            schemaVersion?: number | string;
            minProductVersion?: string;
            source?: string;
            dependencies?: components["schemas"]["IndustryPackDependency"][];
            attachments?: components["schemas"]["IndustryPackAttachment"][];
            checksum?: string;
            payload?: null | components["schemas"]["ProjectPackage"];
        };
        IndustryPackRequest: {
            manifest: components["schemas"]["IndustryPackManifest"];
            baseSha: null | string;
            previewToken?: null | string;
        };
        JsonElement: unknown;
        JsonObject: Record<string, never>;
        KioskConfirmationView: {
            /** Format: int64 */
            id: number | string;
            /** Format: int64 */
            playlistRevision: number | string;
            dutyId: string;
            terminalId: string;
            /** Format: int32 */
            userId: number | string;
            userName: string;
            workstation: null | string;
            /** Format: int32 */
            screenId: null | number | string;
            /** Format: int32 */
            screenRevision: null | number | string;
            requestId: null | string;
            /** Format: int64 */
            confirmedTs: number | string;
        };
        KioskDisplayView: {
            dutyId: string;
            terminalId: string;
            /** Format: int32 */
            userId: number | string;
            userName: string;
            /** Format: int32 */
            screenId: null | number | string;
            screenName: null | string;
            /** Format: int32 */
            screenRevision: null | number | string;
            siteName: string;
            /** Format: int64 */
            lastValidDataTs: null | number | string;
            /** Format: int64 */
            lastSeenTs: number | string;
            /** Format: int64 */
            startedTs: number | string;
            online: boolean;
        };
        KioskDutyEndView: {
            dutyId: string;
            ended: boolean;
        };
        KioskDutyHeartbeatRequest: {
            /** Format: int32 */
            screenId?: null | number | string;
            /** Format: int32 */
            screenRevision?: null | number | string;
            /** Format: int64 */
            lastValidDataTs?: null | number | string;
        };
        KioskDutyRequest: {
            terminalId?: null | string;
            /** Format: int32 */
            screenId?: null | number | string;
            /** Format: int32 */
            screenRevision?: null | number | string;
            /** Format: int64 */
            lastValidDataTs?: null | number | string;
        };
        KioskDutyView: {
            dutyId: string;
            /** Format: int32 */
            playlistId: number | string;
            terminalId: string;
            /** Format: int32 */
            userId: number | string;
            userName: string;
            siteName: string;
            /** Format: int64 */
            startedTs: number | string;
            /** Format: int64 */
            expiresTs: number | string;
            /** Format: int32 */
            screenId: null | number | string;
            /** Format: int32 */
            screenRevision: null | number | string;
            /** Format: int64 */
            lastValidDataTs: null | number | string;
            /** Format: int64 */
            lastSeenTs: number | string;
        };
        KioskDwellBatchRequest: {
            dutyId?: null | string;
            entries?: null | components["schemas"]["KioskDwellEntryRequest"][];
        };
        KioskDwellEntryRequest: {
            entryId?: null | string;
            /** Format: int32 */
            screenId?: number | string;
            /** Format: int32 */
            screenRevision?: null | number | string;
            /** Format: int64 */
            playlistRevision?: null | number | string;
            /** Format: int64 */
            startedTs?: number | string;
            /** Format: int64 */
            endedTs?: number | string;
            trigger?: null | string;
            endReason?: null | string;
        };
        KioskDwellReportResult: {
            /** Format: int32 */
            recorded: number | string;
            /** Format: int32 */
            duplicates: number | string;
        };
        KioskDwellView: {
            /** Format: int64 */
            id: number | string;
            entryId: string;
            dutyId: string;
            terminalId: string;
            /** Format: int32 */
            userId: number | string;
            userName: string;
            /** Format: int32 */
            screenId: number | string;
            /** Format: int32 */
            screenRevision: null | number | string;
            /** Format: int64 */
            playlistRevision: number | string;
            trigger: string;
            /** Format: int64 */
            startedTs: number | string;
            /** Format: int64 */
            endedTs: number | string;
            /** Format: int64 */
            durationMs: number | string;
            endReason: string;
            /** Format: int64 */
            recordedTs: number | string;
        };
        KioskPlaylistAckRequest: {
            /** Format: int64 */
            revision?: number | string;
            dutyId?: null | string;
            requestId?: null | string;
            /** Format: int32 */
            screenId?: null | number | string;
            /** Format: int32 */
            screenRevision?: null | number | string;
        };
        KioskPlaylistAckView: {
            /** Format: int32 */
            id: number | string;
            /** Format: int64 */
            ackRevision: number | string;
            /** Format: int64 */
            ackTs: number | string;
            ackBy: string;
            /** Format: int64 */
            confirmationId?: null | number | string;
            /** @default false */
            alreadyConfirmed: boolean;
            dutyId?: null | string;
        };
        KioskPlaylistRequest: {
            name?: null | string;
            screenIds?: null | (number | string)[];
            /** Format: int32 */
            intervalSeconds?: number | string;
            monitorOnly?: boolean;
            pauseOnAlarm?: boolean;
            pauseAlarmLevels?: null | string[];
            /** Format: int64 */
            revision?: null | number | string;
        };
        LicenseActivateRequest: {
            code: string;
        };
        LicenseRenewalRequestBody: {
            purpose: null | string;
            previousMachineId: null | string;
            note: null | string;
        };
        /** @enum {unknown} */
        LineState: "Unknown" | "Running" | "Stopped" | "Fault" | "Setup";
        LocaleRequest: {
            locale: null | string;
        };
        LockoutRequest: {
            /** Format: int32 */
            deviceId: null | number | string;
            /** Format: int32 */
            tagId: null | number | string;
            kind: components["schemas"]["ControlLockoutKind"];
            reason: null | string;
        };
        LoginRequest: {
            userName: string;
            password: string;
        };
        MaintenancePlan: {
            /** Format: int32 */
            id?: number | string;
            /** Format: int32 */
            assetId?: number | string;
            title?: string;
            /** Format: int32 */
            intervalDays?: number | string;
            owner?: string;
            /** Format: int64 */
            lastCompletedTs?: null | number | string;
            /** Format: int64 */
            nextDueTs?: null | number | string;
            enabled?: boolean;
            /** Format: int64 */
            createdTs?: number | string;
            /** Format: int64 */
            updatedTs?: number | string;
            updatedBy?: string;
        };
        MaintenancePlanRequest: {
            title: string;
            /** Format: int32 */
            intervalDays: number | string;
            owner: null | string;
            /** Format: int64 */
            nextDueTs: null | number | string;
            /** @default true */
            enabled: boolean;
        };
        MaintenanceWorkOrder: {
            /** Format: int32 */
            id?: number | string;
            number?: string;
            title?: string;
            /** Format: int32 */
            assetId?: null | number | string;
            /** Format: int32 */
            deviceId?: null | number | string;
            /** Format: int32 */
            areaId?: number | string;
            type?: components["schemas"]["WorkOrderType"];
            priority?: components["schemas"]["WorkOrderPriority"];
            status?: components["schemas"]["WorkOrderStatus"];
            description?: string;
            assignee?: string;
            reporter?: string;
            /** Format: int64 */
            plannedStartTs?: null | number | string;
            /** Format: int64 */
            plannedEndTs?: null | number | string;
            /** Format: int64 */
            startedTs?: null | number | string;
            /** Format: int64 */
            completedTs?: null | number | string;
            /** Format: int32 */
            downtimeMinutes?: number | string;
            resolution?: string;
            faultCode?: string;
            /** Format: int32 */
            planId?: null | number | string;
            /** Format: int64 */
            createdTs?: number | string;
            /** Format: int64 */
            updatedTs?: number | string;
            updatedBy?: string;
        };
        NotificationChannelRequest: {
            name: string;
            type: components["schemas"]["NotificationChannelType"];
            enabled: boolean;
            settings: null | components["schemas"]["NotificationChannelSettings"];
            secret: null | string;
            /** Format: int64 */
            revision?: null | number | string;
        };
        NotificationChannelSettings: {
            host?: null | string;
            /** Format: int32 */
            port?: number | string;
            useSsl?: boolean;
            userName?: null | string;
            from?: null | string;
            url?: null | string;
            headerName?: null | string;
            supportsIdempotency?: boolean;
            /** Format: int32 */
            timeoutMs?: number | string;
        };
        /** @enum {unknown} */
        NotificationChannelType: "Email" | "Webhook" | "SmsHttp";
        NotificationChannelView: {
            /** Format: int32 */
            id: number | string;
            name: string;
            type: components["schemas"]["NotificationChannelType"];
            enabled: boolean;
            /** Format: int64 */
            revision: number | string;
            settings: null | components["schemas"]["NotificationChannelSettings"];
            hasSecret: boolean;
            secret: null | string;
        };
        NotificationRoute: {
            /** Format: int32 */
            id?: number | string;
            name?: string;
            enabled?: boolean;
            /** Format: int32 */
            channelId?: number | string;
            /** Format: int32 */
            areaId?: null | number | string;
            minLevel?: components["schemas"]["AlarmLevel"];
            /** Format: int32 */
            shiftId?: null | number | string;
            recipients?: string;
            onRaise?: boolean;
            onRecover?: boolean;
            /** Format: int32 */
            escalateAfterMinutes?: null | number | string;
            includeSimulated?: boolean;
            shiftSwitch?: components["schemas"]["NotificationShiftSwitch"];
            /** Format: int32 */
            fallbackChannelId?: null | number | string;
            /** Format: int64 */
            revision?: number | string;
        };
        NotificationRouteRequest: {
            name: string;
            enabled: boolean;
            /** Format: int32 */
            channelId: number | string;
            /** Format: int32 */
            areaId: null | number | string;
            minLevel: components["schemas"]["AlarmLevel"];
            /** Format: int32 */
            shiftId: null | number | string;
            recipients: null | string;
            onRaise: boolean;
            onRecover: boolean;
            /** Format: int32 */
            escalateAfterMinutes: null | number | string;
            /** Format: int64 */
            revision?: null | number | string;
            /** @default false */
            includeSimulated: boolean;
            shiftSwitch?: components["schemas"]["NotificationShiftSwitch"];
            /** Format: int32 */
            fallbackChannelId?: null | number | string;
        };
        /** @enum {unknown} */
        NotificationShiftSwitch: "Keep" | "FollowOnDuty" | "FallbackChannel";
        ObjectAlarmDefinition: {
            key?: string;
            tagKey?: string;
            properties?: components["schemas"]["AlarmRule"];
        };
        ObjectBatchRequest: {
            /** Format: int32 */
            version: number | string;
            instances: components["schemas"]["ObjectInstanceParameters"][];
            /** @default false */
            reuseExistingTags: boolean;
        };
        ObjectBindDeviceRequest: {
            /** Format: int32 */
            version: number | string;
            name: string;
            /** Format: int32 */
            deviceId: number | string;
            /** Format: int32 */
            baseAddress: number | string;
            startAddress: null | string;
        };
        ObjectInstanceParameters: {
            name: string;
            /** Format: int32 */
            deviceId: number | string;
            /** Format: int32 */
            baseAddress: number | string;
            startAddress?: null | string;
        };
        ObjectTagDefinition: {
            key?: string;
            /** Format: int32 */
            addressOffset?: number | string;
            direction?: string;
            required?: boolean;
            aliases?: string[];
            properties?: components["schemas"]["Tag"];
        };
        ObjectTemplateDocument: {
            /** Format: int32 */
            schemaVersion?: number | string;
            tags?: components["schemas"]["ObjectTagDefinition"][];
            alarms?: components["schemas"]["ObjectAlarmDefinition"][];
            panel?: components["schemas"]["ScreenDocument"];
            bindings?: {
                [key: string]: string;
            };
            actionBindings?: {
                [key: string]: string;
            };
        };
        ObjectTemplatePublishRequest: {
            /** Format: int32 */
            revision: number | string;
        };
        ObjectTemplateSaveRequest: {
            name: string;
            /** Format: int32 */
            revision: number | string;
            document: components["schemas"]["ObjectTemplateDocument"];
        };
        ObjectUpgradeBatchRequest: {
            items: components["schemas"]["ObjectUpgradeItem"][];
        };
        ObjectUpgradeItem: {
            /** Format: int32 */
            id: number | string;
            /** Format: int32 */
            version: number | string;
            /** Format: int32 */
            revision: number | string;
            expectedState: string;
            resolutions: null | {
                [key: string]: string;
            };
        };
        ObjectUpgradeRequest: {
            /** Format: int32 */
            version: number | string;
            /** Format: int32 */
            revision: number | string;
            expectedState: null | string;
            resolutions: null | {
                [key: string]: string;
            };
        };
        /** @enum {unknown} */
        OeeLossCategory: "Availability" | "Performance" | "Quality";
        OeeRollupRebuildRequest: {
            /** Format: int32 */
            days: number | string;
        };
        OeeThresholds: {
            clampPerformance?: boolean;
            /** Format: double */
            targetAvailability?: number | string;
            /** Format: double */
            targetPerformance?: number | string;
            /** Format: double */
            targetQuality?: number | string;
            /** Format: double */
            targetOee?: number | string;
            /** Format: int32 */
            topN?: number | string;
        };
        OeeThresholdsRequest: {
            thresholds: components["schemas"]["OeeThresholds"];
            /**
             * Format: int64
             * @default 0
             */
            revision: number | string;
        };
        OpcBrowseRequest: {
            /** @default i=85 */
            nodeId: string;
            /**
             * Format: int32
             * @default 100
             */
            limit: number | string;
            cursor?: null | string;
        };
        OpcImportItem: {
            nodeId: string;
            name: string;
            /** @default false */
            writable: boolean;
        };
        OpcImportRequest: {
            items: components["schemas"]["OpcImportItem"][];
        };
        /** @enum {unknown} */
        OpcSecurityMode: "None" | "Sign" | "SignAndEncrypt";
        /** @enum {unknown} */
        OpcSecurityPolicy: "Basic256Sha256" | "Aes128Sha256RsaOaep" | "Aes256Sha256RsaPss" | "None";
        OutboxAcknowledgeRequest: {
            ids: null | (number | string)[];
        };
        OutboxConfirmRequest: {
            note: null | string;
        };
        OutboxRetryRequest: {
            ids: null | (number | string)[];
        };
        PasswordChangeRequest: {
            currentPassword: string;
            newPassword: string;
        };
        PasswordResetRequest: {
            password: string;
        };
        ProblemDetails: {
            type?: null | string;
            title?: null | string;
            /** Format: int32 */
            status?: null | number | string;
            detail?: null | string;
            instance?: null | string;
        };
        ProcessUnitRequest: {
            name: string;
            /** Format: int32 */
            areaId: number | string;
            description: null | string;
            equipmentModules: null | string[];
            /** Format: int64 */
            revision?: null | number | string;
        };
        ProcessUnitView: {
            /** Format: int32 */
            id: number | string;
            /** Format: int32 */
            areaId: number | string;
            name: string;
            description: null | string;
            equipmentModules: string[];
            /** Format: int64 */
            updatedTs: number | string;
            updatedBy: string;
            /** Format: int64 */
            revision: number | string;
        };
        ProductionBatchCheckRequest: {
            /** Format: int32 */
            recipeId: number | string;
            /** Format: int32 */
            version: number | string;
            /** Format: int32 */
            sequenceId: null | number | string;
            /** Format: int32 */
            unitId: number | string;
        };
        ProductionBatchQuantitiesRequest: {
            /** Format: int32 */
            goodCount: number | string;
            /** Format: int32 */
            scrapCount: number | string;
            /** Format: int32 */
            reworkCount: number | string;
            /** Format: int32 */
            pendingInspectionCount: number | string;
            /** Format: int32 */
            totalCount?: null | number | string;
            note?: null | string;
        };
        ProductionBatchReviewRequest: {
            kind: null | string;
            result: null | string;
            note: null | string;
        };
        ProductionBatchStartRequest: {
            batchNumber: string;
            /** Format: int32 */
            recipeId: number | string;
            /** Format: int32 */
            version: number | string;
            /** Format: int32 */
            sequenceId: null | number | string;
            /** Format: int32 */
            unitId: number | string;
            confirmed: boolean;
            challenge?: null | string;
        };
        ProductionLineRequest: {
            name: string;
            /** Format: int32 */
            areaId: number | string;
            description: null | string;
            /** Format: int32 */
            stateTagId: null | number | string;
            stateMapJson: null | string;
            /** Format: int32 */
            goodCountTagId: null | number | string;
            /** Format: int32 */
            rejectCountTagId: null | number | string;
            /** Format: int32 */
            totalCountTagId: null | number | string;
            /** Format: int32 */
            productId: null | number | string;
            /** Format: double */
            idealCycleSec: number | string;
            /** Format: double */
            ratedUnitsPerHour: null | number | string;
            /** Format: double */
            targetUnitsPerHour: null | number | string;
            enabled: boolean;
            /**
             * Format: int64
             * @default 0
             */
            revision: number | string;
            stateMapStrict?: null | boolean;
            /** Format: int32 */
            stateFreshnessSec?: null | number | string;
            /** Format: int32 */
            countFreshnessSec?: null | number | string;
            /** Format: int64 */
            counterModulus?: null | number | string;
        };
        ProductionProductRequest: {
            name: string;
            code: null | string;
            /** Format: int32 */
            areaId: null | number | string;
            /** Format: double */
            idealCycleSec: number | string;
            /** Format: double */
            ratedUnitsPerHour: null | number | string;
            description: null | string;
            /**
             * Format: int64
             * @default 0
             */
            revision: number | string;
        };
        ProductionShiftRequest: {
            name: string;
            /** Format: int32 */
            areaId: number | string;
            /** Format: int32 */
            startMinute: number | string;
            /** Format: int32 */
            endMinute: number | string;
            /** Format: int32 */
            days: number | string;
            enabled: boolean;
            /**
             * Format: int64
             * @default 0
             */
            revision: number | string;
        };
        ProjectAcceptanceCategoryResult: {
            key: string;
            name: string;
            description: string;
            status: string;
            /** Format: int32 */
            passed: number | string;
            /** Format: int32 */
            warnings: number | string;
            /** Format: int32 */
            failed: number | string;
            checks: components["schemas"]["ProjectAcceptanceCheckResult"][];
        };
        ProjectAcceptanceCheckComparison: {
            ruleKey: string;
            categoryKey: string;
            name: string;
            fromStatus: null | string;
            toStatus: null | string;
            change: string;
            /** Format: int32 */
            fromFindings: number | string;
            /** Format: int32 */
            toFindings: number | string;
            newFindings: components["schemas"]["ProjectAcceptanceFindingDelta"][];
            resolvedFindings: components["schemas"]["ProjectAcceptanceFindingDelta"][];
        };
        ProjectAcceptanceCheckResult: {
            ruleKey: string;
            categoryKey: string;
            name: string;
            description: string;
            status: string;
            summary: string;
            /** Format: int32 */
            examined: number | string;
            readOnly: boolean;
            findings: components["schemas"]["ProjectAcceptanceFinding"][];
        };
        ProjectAcceptanceComparison: {
            fromId: string;
            toId: string;
            /** Format: int64 */
            fromCheckedTs: number | string;
            /** Format: int64 */
            toCheckedTs: number | string;
            sameSnapshot: boolean;
            sameConfig: boolean;
            sameResults: boolean;
            fromStatus: string;
            toStatus: string;
            summary: components["schemas"]["ProjectAcceptanceComparisonSummary"];
            checks: components["schemas"]["ProjectAcceptanceCheckComparison"][];
        };
        ProjectAcceptanceComparisonSummary: {
            /** Format: int32 */
            unchanged: number | string;
            /** Format: int32 */
            improved: number | string;
            /** Format: int32 */
            regressed: number | string;
            /** Format: int32 */
            changed: number | string;
            /** Format: int32 */
            added: number | string;
            /** Format: int32 */
            removed: number | string;
            /** Format: int32 */
            newFindings: number | string;
            /** Format: int32 */
            resolvedFindings: number | string;
            verdict: string;
        };
        ProjectAcceptanceFinding: {
            key: string;
            title: string;
            detail: string;
            severity: string;
            targetType: string;
            targetId: null | string;
            targetName: null | string;
            linkPath: string;
        };
        ProjectAcceptanceFindingDelta: {
            key: string;
            title: string;
            detail: string;
            severity: string;
            targetType: string;
            targetId: null | string;
            targetName: null | string;
            linkPath: string;
        };
        ProjectAcceptanceRecheckRequest: {
            ruleKeys: null | string[];
        };
        ProjectAcceptanceReport: {
            id: string;
            /** Format: int32 */
            sequence: number | string;
            kind: string;
            projectName: string;
            productVersion: string;
            configVersion: string;
            /** Format: int64 */
            checkedTs: number | string;
            /** Format: int64 */
            durationMs: number | string;
            checkedBy: string;
            snapshotHash: string;
            configHash: string;
            dataHash: string;
            resultHash: string;
            readOnly: boolean;
            summary: components["schemas"]["ProjectAcceptanceSummary"];
            categories: components["schemas"]["ProjectAcceptanceCategoryResult"][];
            recheckedRuleKeys: string[];
            previousReportId: null | string;
        };
        ProjectAcceptanceReportSummary: {
            id: string;
            /** Format: int32 */
            sequence: number | string;
            kind: string;
            projectName: string;
            productVersion: string;
            configVersion: string;
            /** Format: int64 */
            checkedTs: number | string;
            checkedBy: string;
            snapshotHash: string;
            resultHash: string;
            status: string;
            resultText: string;
            /** Format: int32 */
            passed: number | string;
            /** Format: int32 */
            warnings: number | string;
            /** Format: int32 */
            failed: number | string;
            /** Format: int32 */
            errors: number | string;
            /** Format: int32 */
            warningFindings: number | string;
            previousReportId: null | string;
            recheckedRuleKeys: string[];
        };
        ProjectAcceptanceSummary: {
            status: string;
            resultText: string;
            /** Format: int32 */
            categories: number | string;
            /** Format: int32 */
            checks: number | string;
            /** Format: int32 */
            passed: number | string;
            /** Format: int32 */
            warnings: number | string;
            /** Format: int32 */
            failed: number | string;
            /** Format: int32 */
            errors: number | string;
            /** Format: int32 */
            warningFindings: number | string;
        };
        ProjectAcceptanceWriteTestReport: {
            id: string;
            projectName: string;
            productVersion: string;
            /** Format: int64 */
            checkedTs: number | string;
            checkedBy: string;
            /** Format: int32 */
            deviceId: number | string;
            deviceName: string;
            /** Format: int32 */
            tagId: number | string;
            tagName: string;
            /** Format: double */
            value: number | string;
            success: boolean;
            /** Format: double */
            readBack: null | number | string;
            message: string;
            /** Format: int64 */
            durationMs: number | string;
            source: string;
        };
        ProjectAcceptanceWriteTestRequest: {
            /** Format: int32 */
            tagId: number | string;
            /** Format: double */
            value: number | string;
            confirm: boolean;
        };
        ProjectGatewayApplyStatus: {
            /** Format: int32 */
            id: number | string;
            name: string;
            enabled: boolean;
            online: boolean;
            agentVersion: null | string;
            currentRevision: null | string;
            appliedRevision: null | string;
            applied: boolean;
            /** Format: int64 */
            lastSeenTs: number | string;
            error: null | string;
        };
        ProjectImportRequest: {
            package: null | components["schemas"]["ProjectPackage"];
            resolution?: components["schemas"]["ConflictResolution"];
            resolutions?: null | {
                [key: string]: components["schemas"]["ConflictResolution"];
            };
            baseSha?: null | string;
            previewToken?: null | string;
        };
        ProjectItem: {
            key?: string;
            areas?: string[];
            data?: components["schemas"]["JsonObject"];
        };
        ProjectPackage: {
            /** Format: int32 */
            format?: number | string;
            product?: string;
            /** Format: int64 */
            exportedTs?: number | string;
            exportedBy?: string;
            partial?: boolean;
            sections?: {
                [key: string]: components["schemas"]["ProjectItem"][];
            };
        };
        ProjectPublishInfo: {
            stage: string;
            error: null | string;
            status?: null | components["schemas"]["ProjectPublishStatus"];
        };
        ProjectPublishStatus: {
            saved: boolean;
            /** Format: int32 */
            versionId: null | number | string;
            runtimeLoaded: boolean;
            runtimeError: null | string;
            gatewaysApplied: boolean;
            gateways: components["schemas"]["ProjectGatewayApplyStatus"][];
        };
        ProjectRollbackRequest: {
            baseSha: null | string;
            previewToken?: null | string;
        };
        ProjectSnapshotRequest: {
            note: null | string;
        };
        /** @enum {unknown} */
        ProtocolType: "ModbusTcp" | "ModbusRtu" | "SiemensS7" | "OpcUa" | "Mqtt" | "SparkplugB" | "MitsubishiMc" | "OmronFins" | "Iec104" | "BacnetIp" | "OpcDa" | "Iec61850" | "ModbusAscii" | "ModbusRtuOverTcp" | "EtherNetIp" | "Inovance" | "Xinje" | "Delta" | "Dnp3" | "Keyence";
        QualityAlarmContextView: {
            /** Format: int64 */
            id: number | string;
            message: string;
            level: components["schemas"]["AlarmLevel"];
            category: string;
            /** Format: int64 */
            startTs: number | string;
            /** Format: int64 */
            endTs: null | number | string;
            state: string;
        };
        QualityAreaPoint: {
            /** Format: int32 */
            areaId: number | string;
            areaName: string;
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            passed: number | string;
            /** Format: int32 */
            failed: number | string;
            /** Format: double */
            yield: null | number | string;
        };
        QualityDayPoint: {
            date: string;
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            passed: number | string;
            /** Format: int32 */
            failed: number | string;
            /** Format: int32 */
            rework: number | string;
            /** Format: int32 */
            scrap: number | string;
            /** Format: double */
            yield: null | number | string;
            /** Format: int64 */
            startTs: number | string;
            /** Format: int64 */
            endTs: number | string;
        };
        QualityDefectCodeRequest: {
            code: string;
            name: string;
            category: null | string;
            description: null | string;
            /** @default true */
            enabled: boolean;
        };
        QualityDefectPoint: {
            /** Format: int32 */
            defectCodeId: null | number | string;
            code: string;
            name: string;
            category: string;
            /** Format: int32 */
            count: number | string;
            /**
             * Format: int32
             * @default 0
             */
            uniqueUnits: number | string;
        };
        QualityDeleteRequest: {
            reason: null | string;
            /** Format: int64 */
            expectedVersion?: null | number | string;
        };
        QualityDevicePoint: {
            /** Format: int32 */
            deviceId: number | string;
            deviceName: string;
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            passed: number | string;
            /** Format: int32 */
            failed: number | string;
            /** Format: double */
            yield: null | number | string;
        };
        QualityDispositionCloseRequest: {
            note: null | string;
        };
        QualityDispositionDecideRequest: {
            method: null | string;
            owner: null | string;
            basis: null | string;
            /** Format: int64 */
            dueTs: null | number | string;
        };
        QualityDispositionEventView: {
            /** Format: int64 */
            id: number | string;
            /** Format: int64 */
            ts: number | string;
            user: string;
            action: string;
            fromStatus: components["schemas"]["QualityDispositionStatus"];
            toStatus: components["schemas"]["QualityDispositionStatus"];
            basis: string;
            note: string;
        };
        QualityDispositionListItem: {
            /** Format: int32 */
            id: number | string;
            /** Format: int32 */
            inspectionId: number | string;
            /** Format: int32 */
            round: number | string;
            sn: string;
            batchNo: string;
            product: string;
            /** Format: int32 */
            areaId: number | string;
            inspectionResult: components["schemas"]["QualityResult"];
            status: components["schemas"]["QualityDispositionStatus"];
            method: components["schemas"]["QualityDispositionMethod"];
            owner: string;
            basis: string;
            /** Format: int64 */
            openedTs: number | string;
            /** Format: int64 */
            dueTs: null | number | string;
            /** Format: int64 */
            closedTs: null | number | string;
        };
        /** @enum {unknown} */
        QualityDispositionMethod: "None" | "Rework" | "Scrap";
        QualityDispositionOpenRequest: {
            owner: null | string;
            basis: null | string;
            /** Format: int64 */
            dueTs: null | number | string;
        };
        QualityDispositionPageView: {
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            page: number | string;
            /** Format: int32 */
            pageSize: number | string;
            items: components["schemas"]["QualityDispositionListItem"][];
        };
        /** @enum {unknown} */
        QualityDispositionStatus: "Pending" | "Rework" | "Scrap" | "Recheck" | "Closed" | null;
        QualityDispositionView: {
            /** Format: int32 */
            id: number | string;
            /** Format: int32 */
            inspectionId: number | string;
            /** Format: int32 */
            round: number | string;
            status: components["schemas"]["QualityDispositionStatus"];
            method: components["schemas"]["QualityDispositionMethod"];
            owner: string;
            basis: string;
            /** Format: int64 */
            openedTs: number | string;
            openedBy: string;
            /** Format: int64 */
            dueTs: null | number | string;
            /** Format: int64 */
            decidedTs: null | number | string;
            decidedBy: string;
            /** Format: int64 */
            closedTs: null | number | string;
            closedBy: string;
            closeNote: string;
            /** Format: int32 */
            recheckInspectionId: null | number | string;
            /** Format: int64 */
            updatedTs: number | string;
            events: components["schemas"]["QualityDispositionEventView"][];
        };
        QualityInspectionContextView: {
            /** Format: int32 */
            inspectionId: number | string;
            sn: string;
            /** Format: int64 */
            ts: number | string;
            /** Format: int32 */
            processUnitId: null | number | string;
            processUnitName: null | string;
            defectCode: null | string;
            defectName: null | string;
            recipe: null | components["schemas"]["QualityRecipeContextView"];
            alarms: components["schemas"]["QualityAlarmContextView"][];
            /** Format: int32 */
            trendTagId: null | number | string;
            /** Format: int64 */
            trendFrom: number | string;
            /** Format: int64 */
            trendTo: number | string;
        };
        QualityInspectionItemRequest: {
            /** Format: int32 */
            standardItemId: null | number | string;
            name: null | string;
            unit: null | string;
            /** Format: double */
            nominal: null | number | string;
            /** Format: double */
            lowerTolerance: null | number | string;
            /** Format: double */
            upperTolerance: null | number | string;
            /** Format: double */
            measuredValue: null | number | string;
            note: null | string;
            /** Format: int32 */
            seq?: null | number | string;
            instrument?: null | string;
            /** Format: double */
            rawReading?: null | number | string;
        };
        QualityInspectionItemView: {
            /** Format: int64 */
            id: number | string;
            /** Format: int32 */
            standardItemId: null | number | string;
            /** Format: int32 */
            tagId: null | number | string;
            /** Format: int32 */
            seq: number | string;
            name: string;
            unit: string;
            /** Format: double */
            nominal: null | number | string;
            /** Format: double */
            lowerTolerance: null | number | string;
            /** Format: double */
            upperTolerance: null | number | string;
            /** Format: double */
            measuredValue: null | number | string;
            passed: boolean;
            note: string;
            required: boolean;
            measured: boolean;
            /** @default  */
            instrument: string;
            /** Format: double */
            rawReading?: null | number | string;
        };
        QualityInspectionPageResponse: {
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            page: number | string;
            /** Format: int32 */
            pageSize: number | string;
            items: components["schemas"]["QualityInspectionView"][];
            nextCursor?: null | string;
            /** @default false */
            hasMore: boolean;
        };
        QualityInspectionRequest: {
            sn: null | string;
            batchNo: null | string;
            product: null | string;
            /** Format: int32 */
            areaId: number | string;
            /** Format: int32 */
            deviceId: null | number | string;
            /** Format: int32 */
            tagId: null | number | string;
            result: null | components["schemas"]["QualityResult"];
            /** Format: int32 */
            defectCodeId: null | number | string;
            inspector: null | string;
            /** Format: int64 */
            ts: null | number | string;
            note: null | string;
            amendmentReason?: null | string;
            /** Format: int64 */
            expectedVersion?: null | number | string;
            /** Format: int32 */
            productId?: null | number | string;
            /** Format: int32 */
            processUnitId?: null | number | string;
            /** Format: int32 */
            standardId?: null | number | string;
            /** Format: int32 */
            standardVersion?: null | number | string;
            matchSource?: null | string;
            /** Format: int32 */
            snBindingId?: null | number | string;
            /** Format: int32 */
            recheckOfId?: null | number | string;
            items?: null | components["schemas"]["QualityInspectionItemRequest"][];
            instrument?: null | string;
            /** Format: double */
            rawReading?: null | number | string;
        };
        QualityInspectionView: {
            /** Format: int32 */
            id: number | string;
            sn: string;
            batchNo: string;
            product: string;
            /** Format: int32 */
            areaId: number | string;
            /** Format: int32 */
            deviceId: null | number | string;
            /** Format: int32 */
            tagId: null | number | string;
            result: components["schemas"]["QualityResult"];
            /** Format: int32 */
            defectCodeId: null | number | string;
            defectCode: null | string;
            defectName: null | string;
            defectCategory: null | string;
            inspector: string;
            /** Format: int64 */
            ts: number | string;
            note: string;
            createdBy: string;
            deviceName: null | string;
            tagName: null | string;
            /** Format: int64 */
            createdTs: number | string;
            /** Format: int64 */
            updatedTs: number | string;
            updatedBy: string;
            amendmentReason: string;
            /** Format: int64 */
            deletedTs: null | number | string;
            deletedBy: null | string;
            deleteReason: null | string;
            /** Format: int64 */
            version: number | string;
            /** Format: int32 */
            recheckOfId: null | number | string;
            /** Format: int32 */
            productId: null | number | string;
            productName: null | string;
            /** Format: int32 */
            processUnitId: null | number | string;
            processUnitName: null | string;
            /** Format: int32 */
            standardId: null | number | string;
            /** Format: int32 */
            standardVersion: null | number | string;
            matchSource: string;
            /** Format: int32 */
            snBindingId: null | number | string;
            dispositionStatus: null | components["schemas"]["QualityDispositionStatus"];
            /** Format: int32 */
            dispositionId: null | number | string;
            items: components["schemas"]["QualityInspectionItemView"][];
            /** @default  */
            instrument: string;
            standardName?: null | string;
        };
        QualityProcessUnitPoint: {
            /** Format: int32 */
            processUnitId: number | string;
            processUnitName: string;
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            passed: number | string;
            /** Format: int32 */
            failed: number | string;
            /** Format: double */
            yield: null | number | string;
        };
        QualityRecheckRequest: {
            result: null | components["schemas"]["QualityResult"];
            /** Format: int32 */
            defectCodeId: null | number | string;
            inspector: null | string;
            /** Format: int64 */
            ts: null | number | string;
            note: null | string;
            items: null | components["schemas"]["QualityInspectionItemRequest"][];
            instrument?: null | string;
            /** Format: double */
            rawReading?: null | number | string;
        };
        QualityRecipeContextView: {
            batchNo: string;
            recipeName: string;
            /** Format: int32 */
            recipeVersion: number | string;
            status: string;
            /** Format: int64 */
            startedTs: null | number | string;
            /** Format: int64 */
            endedTs: null | number | string;
        };
        /** @enum {unknown} */
        QualityResult: "Passed" | "Failed" | "Rework" | "Scrap";
        QualitySnBindingRequest: {
            sn: null | string;
            batchNo: null | string;
            product: null | string;
            /** Format: int32 */
            areaId: number | string;
            /** Format: int32 */
            deviceId: null | number | string;
            /** Format: int32 */
            processUnitId: null | number | string;
            /** @default true */
            active: boolean;
            source?: null | string;
            /** Format: int32 */
            productId?: null | number | string;
        };
        QualitySnBindingView: {
            /** Format: int32 */
            id: number | string;
            sn: string;
            batchNo: string;
            product: string;
            /** Format: int32 */
            productId: null | number | string;
            /** Format: int32 */
            areaId: number | string;
            /** Format: int32 */
            deviceId: null | number | string;
            /** Format: int32 */
            processUnitId: null | number | string;
            active: boolean;
            source: string;
            createdBy: string;
            /** Format: int64 */
            createdTs: number | string;
            /** Format: int64 */
            updatedTs: number | string;
        };
        QualitySnCandidateView: {
            source: string;
            /** Format: int32 */
            bindingId: null | number | string;
            sn: string;
            batchNo: string;
            product: string;
            /** Format: int32 */
            productId: null | number | string;
            /** Format: int32 */
            areaId: number | string;
            /** Format: int32 */
            deviceId: null | number | string;
            /** Format: int32 */
            processUnitId: null | number | string;
            /** Format: int64 */
            ts: number | string;
        };
        QualitySnImportRequest: {
            csv: null | string;
        };
        QualitySnImportResult: {
            /** Format: int32 */
            imported: number | string;
            /** Format: int32 */
            updated: number | string;
            /** Format: int32 */
            skipped: number | string;
            errors: string[];
        };
        QualitySnMatchView: {
            status: string;
            candidates: components["schemas"]["QualitySnCandidateView"][];
        };
        QualitySnTraceView: {
            sn: string;
            product: null | string;
            batchNo: null | string;
            finalStatus: string;
            firstPassed: boolean;
            /** Format: int32 */
            firstPassCount: number | string;
            /** Format: int32 */
            recheckCount: number | string;
            /** Format: int32 */
            dispositionCount: number | string;
            timeline: components["schemas"]["QualityTraceEventView"][];
            inspections: components["schemas"]["QualityInspectionView"][];
            dispositions: components["schemas"]["QualityDispositionView"][];
        };
        QualityStandardItemRequest: {
            /** Format: int32 */
            id: null | number | string;
            /** Format: int32 */
            seq: number | string;
            name: null | string;
            unit: null | string;
            /** Format: double */
            nominal: null | number | string;
            /** Format: double */
            lowerTolerance: null | number | string;
            /** Format: double */
            upperTolerance: null | number | string;
            required: boolean;
            method: null | string;
            /** Format: int32 */
            tagId: null | number | string;
            description: null | string;
        };
        QualityStandardItemView: {
            /** Format: int32 */
            id: number | string;
            /** Format: int32 */
            seq: number | string;
            name: string;
            unit: string;
            /** Format: double */
            nominal: null | number | string;
            /** Format: double */
            lowerTolerance: null | number | string;
            /** Format: double */
            upperTolerance: null | number | string;
            required: boolean;
            method: null | string;
            /** Format: int32 */
            tagId: null | number | string;
            description: null | string;
        };
        QualityStandardRequest: {
            name: null | string;
            /** Format: int32 */
            productId: number | string;
            /** Format: int32 */
            processUnitId: number | string;
            description: null | string;
            /** Format: int64 */
            revision: null | number | string;
            items: null | components["schemas"]["QualityStandardItemRequest"][];
        };
        /** @enum {unknown} */
        QualityStandardStatus: "Draft" | "Active" | "Retired" | null;
        QualityStandardView: {
            /** Format: int32 */
            id: number | string;
            name: string;
            /** Format: int32 */
            productId: number | string;
            productName: null | string;
            /** Format: int32 */
            processUnitId: number | string;
            processUnitName: null | string;
            /** Format: int32 */
            version: number | string;
            status: string;
            /** Format: int64 */
            effectiveFrom: null | number | string;
            /** Format: int64 */
            effectiveTo: null | number | string;
            description: string;
            /** Format: int64 */
            revision: number | string;
            /** Format: int64 */
            updatedTs: number | string;
            updatedBy: string;
            items: components["schemas"]["QualityStandardItemView"][];
        };
        QualitySummaryView: {
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            passed: number | string;
            /** Format: int32 */
            failed: number | string;
            /** Format: int32 */
            rework: number | string;
            /** Format: int32 */
            scrap: number | string;
            /** Format: double */
            yield: null | number | string;
            /** Format: double */
            firstPassYield: null | number | string;
            /** Format: double */
            finalYield: null | number | string;
            /** Format: double */
            scrapRate: null | number | string;
            /** Format: double */
            reworkRate: null | number | string;
            /** Format: double */
            defectRate: null | number | string;
            /** Format: int32 */
            pendingDispositions: number | string;
            /** Format: int32 */
            overdueDispositions: number | string;
            /** Format: int32 */
            openDispositionsAll: number | string;
            /** Format: int32 */
            overdueDispositionsAll: number | string;
            /** Format: int32 */
            firstPassPassed: number | string;
            /** Format: int32 */
            firstPassTotal: number | string;
            /** Format: int32 */
            finalProductPassed: number | string;
            /** Format: int32 */
            finalProductSettled: number | string;
            /** Format: double */
            finalProductYield: null | number | string;
            /** Format: int32 */
            pendingUnits: number | string;
            /** Format: int64 */
            fromTs: number | string;
            /** Format: int64 */
            toTs: number | string;
            byDay: components["schemas"]["QualityDayPoint"][];
            byDefect: components["schemas"]["QualityDefectPoint"][];
            byArea: components["schemas"]["QualityAreaPoint"][];
            byDevice: components["schemas"]["QualityDevicePoint"][];
            byProcessUnit: components["schemas"]["QualityProcessUnitPoint"][];
            /**
             * Format: int32
             * @default 0
             */
            productionUnits: number | string;
            /**
             * Format: int32
             * @default 0
             */
            firstPassFailed: number | string;
            /**
             * Format: int32
             * @default 0
             */
            finalProductFailed: number | string;
        };
        QualityTraceEventView: {
            kind: string;
            /** Format: int64 */
            ts: number | string;
            title: string;
            /** Format: int32 */
            inspectionId: null | number | string;
            /** Format: int32 */
            dispositionId: null | number | string;
            result: null | string;
            note: null | string;
            actor: null | string;
            /** Format: int32 */
            standardId: null | number | string;
            /** Format: int32 */
            standardVersion: null | number | string;
            standardName: null | string;
            items: null | components["schemas"]["QualityInspectionItemView"][];
        };
        RealtimeBatchRequest: {
            tagIds: (number | string)[];
        };
        RealtimeFreshness: {
            /** Format: int32 */
            tagId: number | string;
            /** Format: int64 */
            staleAfterMs: number | string;
        };
        ReasonRequest: {
            reason: null | string;
        };
        RecipeDownloadRequest: {
            /** Format: int32 */
            version: number | string;
            confirmed: boolean;
            challenge?: null | string;
        };
        RecipeParameter: {
            key?: string;
            name?: string;
            /** Format: int32 */
            tagId?: number | string;
            unit?: null | string;
            /** Format: double */
            min?: null | number | string;
            /** Format: double */
            max?: null | number | string;
            /** Format: double */
            defaultValue?: null | number | string;
            /** Format: int32 */
            stagingTagId?: null | number | string;
        };
        RecipeRequest: {
            /** Format: int32 */
            templateId: number | string;
            name: string;
            description: null | string;
            values: components["schemas"]["RecipeValue"][];
            note: null | string;
            /**
             * Format: int32
             * @default 0
             */
            version: number | string;
        };
        RecipeTemplateRequest: {
            name: string;
            /** Format: int32 */
            areaId: number | string;
            description: null | string;
            dualApproval: boolean;
            parameters: components["schemas"]["RecipeParameter"][];
            /**
             * Format: int64
             * @default 0
             */
            revision: number | string;
            /** Format: int32 */
            unitId?: null | number | string;
            /** Format: int32 */
            stagingApplyTagId?: null | number | string;
        };
        RecipeUploadRequest: {
            /** Format: int32 */
            templateId: number | string;
            /** Format: int32 */
            recipeId: null | number | string;
            name: null | string;
            note: null | string;
            /** @default false */
            confirmSimulated: boolean;
        };
        RecipeValue: {
            key?: string;
            /** Format: double */
            value?: number | string;
        };
        RecipeVerifyRequest: {
            result: components["schemas"]["RecipeVerifyResult"];
            note: null | string;
        };
        /** @enum {unknown} */
        RecipeVerifyResult: "None" | "Matched" | "Adjusted" | "Unresolved" | "Pending";
        ReportColumn: {
            key?: string;
            title?: string;
            kind?: components["schemas"]["ReportColumnKind"];
            /** Format: int32 */
            tagId?: null | number | string;
            /** Format: int32 */
            jobId?: null | number | string;
            output?: null | string;
            /** Format: double */
            factor?: number | string;
            /** Format: int32 */
            minLevel?: null | number | string;
            formula?: null | string;
            /** Format: int32 */
            decimals?: number | string;
            unit?: null | string;
            includeSimulated?: boolean;
        };
        /** @enum {unknown} */
        ReportColumnKind: "TagAvg" | "TagMax" | "TagMin" | "TagDiff" | "TagSum" | "CalcSnapshot" | "AlarmCount" | "Formula" | "AlarmKpi" | "OeeKpi";
        ReportDiff: {
            /** Format: int64 */
            baseRunId: number | string;
            /** Format: int32 */
            baseVersion: number | string;
            /** Format: int32 */
            currentVersion: null | number | string;
            /** Format: int32 */
            templateId: number | string;
            templateName: string;
            periodKey: string;
            /** Format: int64 */
            fromTs: number | string;
            /** Format: int64 */
            toTs: number | string;
            hasChanges: boolean;
            /** Format: int32 */
            changedRowCount: number | string;
            /** Format: int32 */
            changedCellCount: number | string;
            /** Format: double */
            totalAbsDelta: number | string;
            /** Format: int64 */
            baseDataCutoffTs: number | string;
            /** Format: int64 */
            currentDataCutoffTs: null | number | string;
            /** Format: int64 */
            baseGapDurationMs: number | string;
            /** Format: int64 */
            currentGapDurationMs: null | number | string;
            /** Format: double */
            baseAggregationProgress: number | string;
            /** Format: double */
            currentAggregationProgress: null | number | string;
            /** Format: int64 */
            baseCalendarVersion: number | string;
            /** Format: int64 */
            currentCalendarVersion: null | number | string;
            /** Format: int64 */
            baseTemplateRevision: number | string;
            /** Format: int64 */
            currentTemplateRevision: null | number | string;
            reason: string;
            /** Format: int64 */
            generatedTs: number | string;
            rows: components["schemas"]["ReportDiffRow"][];
            changes: components["schemas"]["ReportDiffCell"][];
        };
        ReportDiffCell: {
            rowLabel: string;
            /** Format: int64 */
            rowFrom: number | string;
            /** Format: int64 */
            rowTo: number | string;
            columnKey: string;
            columnTitle: string;
            /** Format: double */
            baseValue: null | number | string;
            /** Format: double */
            newValue: null | number | string;
            /** Format: double */
            delta: null | number | string;
            reason: string;
        };
        ReportDiffRow: {
            label: string;
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            reason: string;
            changes: components["schemas"]["ReportDiffCell"][];
        };
        ReportGeneratePreview: {
            periodKey: string;
            /** Format: int64 */
            fromTs: number | string;
            /** Format: int64 */
            toTs: number | string;
            fromText: string;
            toText: string;
            /** Format: int32 */
            version: number | string;
            /** Format: int32 */
            existingVersions: number | string;
        };
        ReportGenerateRequest: {
            /** Format: int64 */
            at: null | number | string;
            reason?: null | string;
        };
        ReportJobRequest: {
            /** Format: int32 */
            templateId: number | string;
            /** Format: int64 */
            at: null | number | string;
            /** Format: int64 */
            revisionOfRunId: null | number | string;
            reason: null | string;
        };
        ReportJobView: {
            /** Format: int64 */
            id: number | string;
            /** Format: int32 */
            templateId: number | string;
            templateName: string;
            /** Format: int32 */
            areaId: number | string;
            periodKey: string;
            /** Format: int64 */
            fromTs: number | string;
            /** Format: int64 */
            toTs: number | string;
            /** Format: int64 */
            atTs: null | number | string;
            trigger: string;
            /** Format: int32 */
            requestedById: null | number | string;
            requestedBy: string;
            /** Format: int64 */
            requestedTs: number | string;
            status: string;
            /** Format: int32 */
            progress: number | string;
            stage: string;
            /** Format: int32 */
            attempts: number | string;
            error: string;
            /** Format: int64 */
            runId: null | number | string;
            /** Format: int64 */
            startedTs: null | number | string;
            /** Format: int64 */
            completedTs: null | number | string;
            /** Format: int64 */
            cancelledTs: null | number | string;
            /** Format: int64 */
            revisionOfRunId: null | number | string;
            revisionReason: string;
        };
        /** @enum {unknown} */
        ReportPeriod: "Shift" | "Day" | "Month";
        ReportPoint: {
            /** Format: int64 */
            ts: number | string;
            /** Format: double */
            avg: number | string;
            /** Format: double */
            min: number | string;
            /** Format: double */
            max: number | string;
            /** Format: int32 */
            count: number | string;
        };
        ReportResult: {
            type: string;
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            series: components["schemas"]["ReportSeries"][];
            /** Format: int32 */
            selected?: number | string;
            /** Format: int32 */
            withData?: number | string;
        };
        ReportRevisionPreviewRequest: {
            /** Format: int64 */
            at: null | number | string;
            reason: null | string;
        };
        ReportRevisionRequest: {
            /** Format: int64 */
            at: null | number | string;
            reason: null | string;
        };
        ReportRevisionResult: {
            /** Format: int64 */
            id: number | string;
            /** Format: int64 */
            runId: number | string;
            /** Format: int32 */
            version: number | string;
            run: unknown;
            diff: components["schemas"]["ReportDiff"];
        };
        ReportRunRevisionJobRequest: {
            reason: null | string;
        };
        ReportSeries: {
            /** Format: int32 */
            tagId?: number | string;
            points?: components["schemas"]["ReportPoint"][];
            noDataReason?: null | string;
        };
        ReportSignRequest: {
            step: string;
            decision: string;
            reason: string;
            password: string;
        };
        ReportTemplateRequest: {
            name: string;
            period: components["schemas"]["ReportPeriod"];
            /** Format: int32 */
            areaId: number | string;
            shiftStarts: null | string;
            columns: null | components["schemas"]["ReportColumn"][];
            scheduleEnabled: boolean;
            /** Format: int32 */
            scheduleDelayMin: null | number | string;
            /** Format: int32 */
            emailChannelId: null | number | string;
            emailRecipients: null | string;
            /**
             * Format: int64
             * @default 0
             */
            revision: number | string;
        };
        /** @enum {unknown} */
        S7Cpu: "S7200" | "S7300" | "S7400" | "S71200" | "S71500";
        ScreenAction: {
            type?: string;
            /** Format: int32 */
            screenId?: null | number | string;
            /** Format: int32 */
            tagId?: null | number | string;
            /** Format: double */
            value?: number | string;
            /** Format: int32 */
            sequenceId?: null | number | string;
            /** Format: int32 */
            recipeId?: null | number | string;
            /** Format: int32 */
            jobId?: null | number | string;
            bind?: null | string;
        };
        ScreenAnimation: {
            type?: string;
            source?: string;
            /** Format: int32 */
            tagId?: null | number | string;
            /** Format: double */
            from?: number | string;
            /** Format: double */
            to?: number | string;
            /** Format: double */
            outFrom?: number | string;
            /** Format: double */
            outTo?: number | string;
        };
        ScreenBinding: {
            key?: string;
            /** Format: int32 */
            tagId?: null | number | string;
        };
        ScreenChartOptions: {
            legend?: null | boolean;
            grid?: null | boolean;
            dataLabels?: null | boolean;
            yUnit?: null | string;
            targetLines?: null | components["schemas"]["ScreenTargetLine"][];
        };
        ScreenCommandRequest: {
            /** Format: int32 */
            publishedRevision: number | string;
            /** Format: uuid */
            requestId?: null | string;
            /** @default false */
            confirmed: boolean;
            /** Format: double */
            value?: null | number | string;
            operation?: null | string;
            phase?: null | string;
        };
        ScreenCreateRequest: {
            name: string;
            /** Format: int32 */
            areaId?: null | number | string;
            /** Format: int32 */
            folderId?: null | number | string;
        };
        ScreenDocument: {
            /** Format: int32 */
            schemaVersion?: number | string;
            /** Format: double */
            width?: number | string;
            /** Format: double */
            height?: number | string;
            background?: string;
            nodes?: components["schemas"]["ScreenNode"][];
            sourceVersions?: null | {
                [key: string]: number | string;
            };
            symbolAssets?: null | {
                [key: string]: string;
            };
            styleClasses?: null | {
                [key: string]: components["schemas"]["ScreenStyleClass"];
            };
            allowExternalImages?: null | boolean;
            variables?: null | {
                [key: string]: string;
            };
        };
        ScreenFolderMoveRequest: {
            /** Format: int32 */
            folderId: null | number | string;
        };
        ScreenFolderRequest: {
            name: string;
            /** Format: int32 */
            areaId?: null | number | string;
            /** Format: int32 */
            parentId?: null | number | string;
            /**
             * Format: int32
             * @default 0
             */
            sortOrder: number | string;
            /** Format: int64 */
            revision?: null | number | string;
        };
        ScreenFolderView: {
            /** Format: int32 */
            id: number | string;
            /** Format: int32 */
            areaId: null | number | string;
            /** Format: int32 */
            parentId: null | number | string;
            name: string;
            /** Format: int32 */
            sortOrder: number | string;
            /** Format: int64 */
            revision: number | string;
        };
        ScreenGaugeBand: {
            /** Format: double */
            from: number | string;
            /** Format: double */
            to: number | string;
            color: string;
        };
        ScreenIssue: {
            nodeId: string;
            message: string;
            category?: null | string;
        };
        ScreenNode: {
            id?: string;
            type?: string;
            /** Format: double */
            x?: number | string;
            /** Format: double */
            y?: number | string;
            /** Format: double */
            width?: number | string;
            /** Format: double */
            height?: number | string;
            /** Format: double */
            rotation?: number | string;
            text?: string;
            color?: string;
            activeColor?: string;
            unit?: string;
            /** Format: int32 */
            decimals?: number | string;
            /** Format: double */
            min?: number | string;
            /** Format: double */
            max?: number | string;
            /** Format: double */
            activeThreshold?: number | string;
            /** Format: int32 */
            tagId?: null | number | string;
            action?: components["schemas"]["ScreenAction"];
            symbol?: null | string;
            /** Format: int32 */
            alarmTagId?: null | number | string;
            templateKey?: null | string;
            /** Format: int32 */
            templateVersion?: null | number | string;
            styleClass?: null | string;
            hideOn?: null | string[];
            bindings?: null | components["schemas"]["ScreenBinding"][];
            bind?: null | string;
            alarmBind?: null | string;
            texts?: null | {
                [key: string]: string;
            };
            /** Format: double */
            fontSize?: null | number | string;
            align?: null | string;
            wrap?: null | boolean;
            autoFit?: null | boolean;
            bold?: null | boolean;
            /** Format: double */
            opacity?: null | number | string;
            /** Format: double */
            borderWidth?: null | number | string;
            /** Format: double */
            radius?: null | number | string;
            groupId?: null | string;
            locked?: null | boolean;
            hidden?: null | boolean;
            tags?: null | (number | string)[];
            tagBinds?: null | string[];
            animationBind?: null | string;
            /** Format: double */
            windowSec?: null | number | string;
            /** Format: int32 */
            lineId?: null | number | string;
            animation?: null | components["schemas"]["ScreenAnimation"];
            points?: null | components["schemas"]["ScreenPoint"][];
            states?: null | components["schemas"]["ScreenState"][];
            source?: null | components["schemas"]["ScreenPort"];
            target?: null | components["schemas"]["ScreenPort"];
            commands?: null | components["schemas"]["ScreenPanelCommand"][];
            /** Format: double */
            releaseValue?: null | number | string;
            /** Format: int32 */
            pulseMs?: null | number | string;
            /** Format: int32 */
            maxHoldMs?: null | number | string;
            resetMode?: null | string;
            /** Format: int32 */
            silenceMinutes?: null | number | string;
            /** Format: int32 */
            recipeTemplateId?: null | number | string;
            gaugeBands?: null | components["schemas"]["ScreenGaugeBand"][];
            /** Format: double */
            setpoint?: null | number | string;
            tableColumns?: null | string[];
            chartOptions?: null | components["schemas"]["ScreenChartOptions"];
        };
        ScreenPanelCommand: {
            key?: string;
            label?: string;
            /** Format: int32 */
            tagId?: null | number | string;
            bind?: null | string;
            /** Format: double */
            value?: number | string;
        };
        ScreenPoint: {
            /** Format: double */
            x: number | string;
            /** Format: double */
            y: number | string;
        };
        ScreenPort: {
            nodeId: string;
            port: string;
        };
        ScreenRevisionRequest: {
            /** Format: int32 */
            revision: number | string;
            note?: null | string;
            /** @default false */
            confirmWarnings: boolean;
        };
        ScreenRollbackRequest: {
            /** Format: int32 */
            revision: number | string;
            /** Format: int32 */
            targetRevision: number | string;
            note: null | string;
        };
        ScreenRuntimeReportRequest: {
            kind: string;
            message?: null | string;
            /** Format: int32 */
            publishedRevision?: null | number | string;
        };
        ScreenSaveRequest: {
            name: string;
            /** Format: int32 */
            revision: number | string;
            document: components["schemas"]["ScreenDocument"];
            /** Format: int32 */
            areaId?: null | number | string;
            /** @default false */
            updateArea: boolean;
            /** Format: int32 */
            folderId?: null | number | string;
            /** @default false */
            updateFolder: boolean;
        };
        ScreenSearchTermRow: {
            /** Format: int32 */
            screenId: number | string;
            terms: string[];
        };
        ScreenState: {
            /** Format: double */
            value: number | string;
            label: string;
            color: string;
        };
        ScreenStyleClass: {
            color?: null | string;
            activeColor?: null | string;
            /** Format: double */
            fontSize?: null | number | string;
            /** Format: double */
            borderWidth?: null | number | string;
            /** Format: double */
            radius?: null | number | string;
        };
        ScreenTagIndexEntry: {
            /** Format: int32 */
            tagId: number | string;
            screens: components["schemas"]["ScreenTagScreen"][];
        };
        ScreenTagScreen: {
            /** Format: int32 */
            id: number | string;
            name: string;
        };
        ScreenTargetLine: {
            /** Format: double */
            value: number | string;
            color: string;
            label: null | string;
        };
        ScriptDiagnostic: {
            message: string;
            file: string;
            /** Format: int32 */
            startLine: number | string;
            /** Format: int32 */
            startColumn: number | string;
            /** Format: int32 */
            endLine: number | string;
            /** Format: int32 */
            endColumn: number | string;
        };
        ScriptError: {
            code: string;
            message: string;
            file?: null | string;
            /** Format: int32 */
            line?: null | number | string;
            /** Format: int32 */
            column?: null | number | string;
        };
        ScriptLibraryCompileRequest: {
            source: null | string;
        };
        ScriptLibraryInput: {
            name: string;
            source: string;
            /** Format: int64 */
            revision: number | string;
        };
        ScriptPreviewOverride: {
            /** Format: int32 */
            tagId: number | string;
            /** Format: double */
            value: number | string;
            quality: string;
            /** Format: int64 */
            timestamp: number | string;
        };
        ScriptPreviewSample: {
            /** Format: int32 */
            tagId: number | string;
            name: string;
            /** Format: double */
            value: number | string;
            quality: string;
            /** Format: int64 */
            timestamp: number | string;
            good: boolean;
            /** @default false */
            simulated: boolean;
        };
        SequenceRequest: {
            name: string;
            /** Format: int32 */
            areaId: number | string;
            description: null | string;
            dualApproval: boolean;
            steps: components["schemas"]["ControlSequenceStep"][];
            /**
             * Format: int64
             * @default 0
             */
            revision: number | string;
            /** Format: int32 */
            unitId?: null | number | string;
        };
        SequenceStartRequest: {
            confirmed: boolean;
            challenge?: null | string;
        };
        /** @enum {unknown} */
        SerialParity: "None" | "Odd" | "Even";
        SerialPortOwnerResponse: {
            kind: string;
            name: string;
            port: string;
            /** Format: int32 */
            id?: null | number | string;
        };
        SerialPortScanResponse: {
            ports: string[];
            status: string;
            error: null | string;
            owners: components["schemas"]["SerialPortOwnerResponse"][];
        };
        SerialProfileListResponse: {
            items: components["schemas"]["SerialProfileResponse"][];
            /** Format: int32 */
            workerCount: number | string;
            /** Format: int32 */
            effectiveWorkerCount: number | string;
            serialReady: boolean;
        };
        SerialProfileReferencesResponse: {
            name: string;
            publishedReferenced: boolean;
            draftReferenced: boolean;
            uncertain: boolean;
            tasks: components["schemas"]["SerialProfileReferenceTask"][];
        };
        SerialProfileReferenceTask: {
            /** Format: int32 */
            jobId: number | string;
            jobName: string;
            published: boolean;
            draft: boolean;
            publishedUncertain: boolean;
            draftUncertain: boolean;
        };
        SerialProfileRequest: {
            name: string;
            description: null | string;
            enabled: boolean;
            port: string;
            /** Format: int32 */
            baudRate: number | string;
            /** Format: int32 */
            dataBits: number | string;
            parity: components["schemas"]["SerialParity"];
            stopBits: components["schemas"]["SerialStopBits"];
            encoding: string;
            newLine: string;
            /** Format: int32 */
            readTimeoutMs: number | string;
            /** Format: int32 */
            maxReplyChars: number | string;
            dtrEnable: boolean;
            rtsEnable: boolean;
            /**
             * Format: int64
             * @default 0
             */
            revision: number | string;
        };
        SerialProfileResponse: {
            /** Format: int32 */
            id: null | number | string;
            name: string;
            source: string;
            editable: boolean;
            description: string;
            enabled: boolean;
            port: string;
            /** Format: int32 */
            baudRate: number | string;
            /** Format: int32 */
            dataBits: number | string;
            parity: components["schemas"]["SerialParity"];
            stopBits: components["schemas"]["SerialStopBits"];
            encoding: string;
            newLine: string;
            /** Format: int32 */
            readTimeoutMs: number | string;
            /** Format: int32 */
            maxReplyChars: number | string;
            dtrEnable: boolean;
            rtsEnable: boolean;
            /** Format: int64 */
            revision: number | string;
            conflict?: null | string;
            /** Format: int64 */
            lastUsedAt?: null | number | string;
            lastOk?: null | boolean;
            lastError?: null | string;
            /** Format: double */
            lastElapsedMs?: null | number | string;
            /** Format: int64 */
            lastRevision?: null | number | string;
            lastStale?: null | boolean;
            /**
             * Format: int32
             * @default 0
             */
            publishedReferences: number | string;
            /**
             * Format: int32
             * @default 0
             */
            draftReferences: number | string;
            /** @default false */
            referencesUncertain: boolean;
        };
        /** @enum {unknown} */
        SerialStopBits: "One" | "Two";
        SessionResponse: {
            token: string;
            /** Format: date-time */
            expiresAt: string;
            user: components["schemas"]["SessionUserView"];
        };
        SessionUserView: {
            /** Format: int32 */
            id: number | string;
            userName: string;
            displayName: string;
            role: string;
            locale: null | string;
            mustChangePassword: boolean;
            access: components["schemas"]["AccessView"];
        };
        ShiftOutputDifference: {
            output: string;
            /** Format: double */
            oldValue: null | number | string;
            /** Format: double */
            newValue: null | number | string;
            /** Format: double */
            delta: null | number | string;
            /** Format: double */
            relativePercent: null | number | string;
        };
        ShiftSettlement: {
            /** Format: int64 */
            id?: number | string;
            /** Format: int32 */
            jobId?: number | string;
            shiftKey?: string;
            shiftStarts?: string;
            /** Format: int64 */
            fromTs?: number | string;
            /** Format: int64 */
            toTs?: number | string;
            timeZoneId?: string;
            /** Format: int64 */
            calendarVersion?: number | string;
            /** Format: int64 */
            formulaVersion?: number | string;
            formulaHash?: string;
            formula?: string;
            configJson?: string;
            valuesJson?: string;
            /** Format: int32 */
            sampleCount?: number | string;
            /** Format: int32 */
            abnormalSamples?: number | string;
            includesSimulation?: boolean;
            /** Format: double */
            holdSec?: number | string;
            /** Format: double */
            zeroSec?: number | string;
            /** Format: double */
            skipSec?: number | string;
            inputDigest?: string;
            /** Format: int64 */
            settledAtTs?: number | string;
            settledBy?: string;
            note?: null | string;
        };
        ShiftSettlementCompareResult: {
            /** Format: int64 */
            settlementId: number | string;
            /** Format: int32 */
            jobId: number | string;
            shiftKey: string;
            /** Format: int64 */
            fromTs: number | string;
            /** Format: int64 */
            toTs: number | string;
            timeZoneId: string;
            /** Format: int64 */
            calendarVersion: number | string;
            oldFormula: string;
            /** Format: int64 */
            oldFormulaVersion: number | string;
            newFormula: string;
            /** Format: int64 */
            newFormulaVersion: number | string;
            oldValues: {
                [key: string]: number | string;
            };
            newValues: {
                [key: string]: number | string;
            };
            differences: components["schemas"]["ShiftOutputDifference"][];
            abnormalImpacts: components["schemas"]["CalculationAbnormalImpact"][];
            differenceSources: string[];
            summary: string;
        };
        ShiftSettlementRecomputeResult: {
            /** Format: int64 */
            settlementId: number | string;
            /** Format: int32 */
            jobId: number | string;
            shiftKey: string;
            /** Format: int64 */
            fromTs: number | string;
            /** Format: int64 */
            toTs: number | string;
            timeZoneId: string;
            /** Format: int64 */
            calendarVersion: number | string;
            /** Format: int64 */
            formulaVersion: number | string;
            values: {
                [key: string]: number | string;
            };
            timeZoneMatches: boolean;
            calendarVersionMatches: boolean;
            windowMatches: boolean;
            valuesMatch: boolean;
            inputDigestMatches: boolean;
            consistent: boolean;
            differences: components["schemas"]["ShiftOutputDifference"][];
            /** Format: int32 */
            sampleCount: number | string;
            /** Format: int32 */
            abnormalSamples: number | string;
            summary: string;
        };
        ShiftTimeZoneRequest: {
            timeZone: null | string;
        };
        SilenceRequest: {
            /** Format: int32 */
            minutes: null | number | string;
            reason: null | string;
        };
        SimulationFaultRequest: {
            kind: null | string;
            /**
             * Format: int32
             * @default 300
             */
            durationSec: number | string;
        };
        SimulationForceRequest: {
            /** Format: int32 */
            tagId: number | string;
            /** Format: double */
            value: number | string;
        };
        SimulationReleaseRequest: {
            /** Format: int32 */
            tagId: null | number | string;
        };
        SiteInfoResponse: {
            siteName: string;
            demoMode: boolean;
        };
        SparePart: {
            /** Format: int32 */
            id?: number | string;
            code?: string;
            name?: string;
            specification?: string;
            unit?: string;
            /** Format: double */
            stock?: number | string;
            /** Format: double */
            minStock?: number | string;
            location?: string;
            supplier?: string;
            /** Format: double */
            unitPrice?: null | number | string;
            description?: string;
            enabled?: boolean;
            /** Format: int64 */
            createdTs?: number | string;
            /** Format: int64 */
            updatedTs?: number | string;
        };
        SparePartMovement: {
            /** Format: int32 */
            id?: number | string;
            /** Format: int32 */
            partId?: number | string;
            type?: components["schemas"]["SparePartMovementType"];
            /** Format: double */
            quantity?: number | string;
            /** Format: double */
            balanceAfter?: number | string;
            /** Format: int32 */
            workOrderId?: null | number | string;
            requestNo?: null | string;
            operator?: string;
            note?: string;
            /** Format: int64 */
            ts?: number | string;
        };
        SparePartMovementRequest: {
            type: components["schemas"]["SparePartMovementType"];
            /** Format: double */
            quantity: number | string;
            note: null | string;
            /** Format: int32 */
            workOrderId: null | number | string;
            requestNo?: null | string;
        };
        /** @enum {unknown} */
        SparePartMovementType: "In" | "Out" | "Adjust";
        SparePartRequest: {
            code: string;
            name: string;
            specification: null | string;
            unit: null | string;
            /** Format: double */
            stock: number | string;
            /** Format: double */
            minStock: number | string;
            location: null | string;
            supplier: null | string;
            /** Format: double */
            unitPrice: null | number | string;
            description: null | string;
            /** @default true */
            enabled: boolean;
            stockReason?: null | string;
        };
        SpcBaselineView: {
            /** Format: int64 */
            id: number | string;
            /** Format: int32 */
            chartId: number | string;
            /** Format: int32 */
            revision: number | string;
            /** Format: int32 */
            productId: null | number | string;
            /** Format: int32 */
            deviceId: null | number | string;
            processVersion: string;
            /** Format: int64 */
            establishedTs: number | string;
            /** Format: int32 */
            subgroupCount: number | string;
            /** Format: double */
            centerLine: number | string;
            /** Format: double */
            upperControlLimit: number | string;
            /** Format: double */
            lowerControlLimit: number | string;
            /** Format: double */
            rangeCenter: null | number | string;
            /** Format: double */
            rangeUpperControlLimit: null | number | string;
            /** Format: double */
            rangeLowerControlLimit: null | number | string;
            /** Format: double */
            sigmaWithin: number | string;
        };
        SpcChartRequest: {
            name: string;
            enabled: boolean;
            /** Format: int32 */
            areaId: number | string;
            /** Format: int32 */
            tagId: number | string;
            chartType: components["schemas"]["SpcChartType"];
            /** Format: int32 */
            subgroupSize: number | string;
            /** Format: int32 */
            samplingIntervalSec: number | string;
            /** Format: int32 */
            baselineSubgroups: number | string;
            autoLimits: boolean;
            /** Format: double */
            centerLine: null | number | string;
            /** Format: double */
            upperControlLimit: null | number | string;
            /** Format: double */
            lowerControlLimit: null | number | string;
            /** Format: double */
            specUpperLimit: null | number | string;
            /** Format: double */
            specLowerLimit: null | number | string;
            ruleBeyond3Sigma: boolean;
            ruleTwoOfThreeBeyond2Sigma: boolean;
            ruleFourOfFiveBeyond1Sigma: boolean;
            ruleEightOnOneSide: boolean;
            ruleRangeBeyondLimit: boolean;
            description: null | string;
            /**
             * Format: int32
             * @default 0
             */
            revision: number | string;
            /** @default false */
            alarmDuringBaseline: boolean;
            formalAlarmLevel?: null | components["schemas"]["AlarmLevel"];
            samplingMode?: components["schemas"]["SpcSamplingMode"];
            /** Format: int32 */
            productId?: null | number | string;
            /** Format: int32 */
            deviceId?: null | number | string;
            processVersion?: null | string;
        };
        /** @enum {unknown} */
        SpcChartType: "Individuals" | "XbarR";
        SpcPieceSampleRequest: {
            pieceId: null | string;
        };
        /**
         * @default Timer
         * @enum {unknown}
         */
        SpcSamplingMode: "Timer" | "PerPiece" | "PerNewSample";
        SystemHealthIssue: {
            code: string;
            module: string;
            severity: string;
            title: string;
            cause: string;
            impact: string;
            suggestion: string;
            detailPath: string;
            /** Format: int64 */
            detectedAt: number | string;
            diagnosticDetail?: null | string;
        };
        SystemHealthMetric: {
            key: string;
            kind: string;
            /** Format: double */
            value?: null | number | string;
            /** Format: double */
            secondaryValue?: null | number | string;
            text?: null | string;
            level?: null | string;
        };
        SystemHealthModule: {
            module: string;
            status: string;
            /** Format: int64 */
            sampledAt: number | string;
            /** Format: int64 */
            durationMs: number | string;
            timedOut: boolean;
            detailPath: string;
            metrics: components["schemas"]["SystemHealthMetric"][];
            issues: components["schemas"]["SystemHealthIssue"][];
        };
        SystemHealthOverview: {
            status: string;
            /** Format: int64 */
            generatedAt: number | string;
            /** Format: int32 */
            refreshIntervalSeconds: number | string;
            /** Format: int32 */
            moduleTimeoutMs: number | string;
            redacted: boolean;
            viewerScope: string;
            modules: components["schemas"]["SystemHealthModule"][];
            issues: components["schemas"]["SystemHealthIssue"][];
        };
        SystemHealthReport: {
            /** Format: int32 */
            reportVersion: number | string;
            /** Format: int64 */
            exportedAt: number | string;
            redacted: boolean;
            viewerScope: string;
            /** Format: int32 */
            refreshIntervalSeconds: number | string;
            /** Format: int32 */
            moduleTimeoutMs: number | string;
            overview: components["schemas"]["SystemHealthOverview"];
        };
        Tag: {
            /** Format: int32 */
            id?: number | string;
            /** Format: int32 */
            deviceId?: null | number | string;
            /** Format: int32 */
            areaId?: null | number | string;
            kind?: components["schemas"]["TagKind"];
            expression?: string;
            calculationEnabled?: boolean;
            /** Format: int32 */
            calculationIntervalMs?: number | string;
            /** Format: int32 */
            inputMaxAgeMs?: number | string;
            /** Format: int64 */
            calculationRevision?: number | string;
            /** Format: int32 */
            jobId?: null | number | string;
            jobOutput?: null | string;
            name?: string;
            description?: null | string;
            area?: components["schemas"]["TagArea"];
            /** Format: int32 */
            scanRateMs?: null | number | string;
            /** Format: int32 */
            address?: number | string;
            /** Format: int32 */
            dbNumber?: number | string;
            /** Format: int32 */
            bitOffset?: number | string;
            nodeId?: string;
            dataType?: components["schemas"]["TagDataType"];
            /** Format: int32 */
            textLength?: number | string;
            /** Format: double */
            scale?: number | string;
            /** Format: double */
            offset?: number | string;
            unit?: null | string;
            writable?: boolean;
            archiveMode?: components["schemas"]["ArchiveMode"];
            /** Format: double */
            deadband?: number | string;
            /** Format: int32 */
            archivePeriodSec?: number | string;
            /** Format: double */
            minValue?: null | number | string;
            /** Format: double */
            maxValue?: null | number | string;
        };
        TagAnomalySummaryItem: {
            groupKey: string;
            name: string;
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            badQuality: number | string;
            /** Format: int32 */
            stale: number | string;
            /** Format: int32 */
            missing: number | string;
            /** Format: int32 */
            offline: number | string;
        };
        /** @enum {unknown} */
        TagArea: "Coil" | "DiscreteInput" | "HoldingRegister" | "InputRegister" | "DataBlock" | "Memory" | "Input" | "Output" | "OpcNode" | "Address" | null;
        TagBatchCreated: {
            /** Format: int32 */
            created: number | string;
        };
        TagBatchItem: {
            name: string;
            area: components["schemas"]["TagArea"];
            /** Format: int32 */
            address: number | string;
            dataType: components["schemas"]["TagDataType"];
            description?: null | string;
            /**
             * Format: int32
             * @default 1
             */
            dbNumber: number | string;
            /**
             * Format: int32
             * @default 0
             */
            bitOffset: number | string;
            /** @default  */
            nodeId: string;
            /**
             * Format: double
             * @default 1
             */
            scale: number | string;
            /**
             * Format: double
             * @default 0
             */
            offset: number | string;
            unit?: null | string;
            /** @default false */
            writable: boolean;
            archiveMode?: components["schemas"]["ArchiveMode"];
            /**
             * Format: double
             * @default 0
             */
            deadband: number | string;
            /**
             * Format: int32
             * @default 600
             */
            archivePeriodSec: number | string;
            /** Format: double */
            minValue?: null | number | string;
            /** Format: double */
            maxValue?: null | number | string;
            /** Format: int32 */
            scanRateMs?: null | number | string;
            /**
             * Format: int32
             * @default 0
             */
            textLength: number | string;
        };
        TagBatchRequest: {
            /** Format: int32 */
            deviceId: number | string;
            tags: null | components["schemas"]["TagBatchItem"][];
        };
        /** @enum {unknown} */
        TagDataType: "Bool" | "Int16" | "UInt16" | "Int32" | "UInt32" | "Float" | "Double" | "String" | null;
        TagDeleteCheckItem: {
            /** Format: int32 */
            id: number | string;
            name: string;
            references?: null | components["schemas"]["TagDeleteCheckReference"][];
        };
        TagDeleteCheckReference: {
            category: string;
            /** Format: int32 */
            count: number | string;
        };
        TagDeleteCheckRequest: {
            ids: null | (number | string)[];
        };
        TagDeleteCheckView: {
            deletable: components["schemas"]["TagDeleteCheckItem"][];
            referenced: components["schemas"]["TagDeleteCheckItem"][];
            unverifiable: components["schemas"]["TagDeleteCheckItem"][];
        };
        TagDiagnosticsAlarmState: {
            /** Format: int32 */
            enabledRules: number | string;
            /** Format: int32 */
            activeAlarms: number | string;
            latestMessage: null | string;
        };
        TagDiagnosticsArchiveState: {
            mode: string;
            /** Format: int64 */
            lastArchivedTs: null | number | string;
            writerDegraded: boolean;
            /** Format: int64 */
            pendingRecords: number | string;
            /** Format: int64 */
            pendingSpoolSamples: number | string;
            /** Format: int64 */
            lostSamples: number | string;
            lastStatus: null | string;
            /** Format: int64 */
            lastAttemptTs: null | number | string;
            lastError: null | string;
        };
        TagDiagnosticsExport: {
            /** Format: int32 */
            schemaVersion: number | string;
            /** Format: int64 */
            exportedTs: number | string;
            redacted: boolean;
            snapshot: components["schemas"]["TagDiagnosticsSnapshot"];
        };
        TagDiagnosticsFaultItem: {
            kind: components["schemas"]["TagDiagnosticsFaultKind"];
            stage: string;
            message: string;
            /** Format: int64 */
            ts: null | number | string;
        };
        /** @enum {unknown} */
        TagDiagnosticsFaultKind: "None" | "CommunicationFailure" | "ConversionFailure" | "QualityAnomaly" | "ArchiveFailure" | "PushFailure";
        TagDiagnosticsFaultSummary: {
            /** Format: int32 */
            communicationFailures: number | string;
            /** Format: int32 */
            conversionFailures: number | string;
            /** Format: int32 */
            qualityAnomalies: number | string;
            /** Format: int32 */
            archiveFailures: number | string;
            /** Format: int32 */
            pushFailures: number | string;
            active: components["schemas"]["TagDiagnosticsFaultItem"][];
        };
        TagDiagnosticsSample: {
            /** Format: int64 */
            seq: number | string;
            /** Format: int64 */
            ts: number | string;
            /** Format: double */
            readDurationMs: null | number | string;
            /** Format: double */
            rawValue: null | number | string;
            rawText: null | string;
            /** Format: double */
            value: number | string;
            text: null | string;
            quality: components["schemas"]["TagQuality"];
            error: null | string;
            fault: components["schemas"]["TagDiagnosticsFaultKind"];
            faultStage: null | string;
            archiveStatus: string;
            /** Format: int64 */
            archiveTs: null | number | string;
            archiveError: null | string;
            archiveDetail: null | string;
            pushStatus: string;
            /** Format: int64 */
            pushTs: null | number | string;
            /** Format: int32 */
            pushSubscribers: number | string;
            pushError: null | string;
        };
        TagDiagnosticsSession: {
            active: boolean;
            recording: boolean;
            watching: boolean;
            tracking: boolean;
            watchSessionId: null | string;
            /** Format: int32 */
            watcherCount: number | string;
            /** Format: int32 */
            sampleCount: number | string;
            /** Format: int32 */
            sampleCapacity: number | string;
            /** Format: int64 */
            openedAtTs: null | number | string;
            /** Format: int64 */
            watchUntilTs: null | number | string;
            /** Format: int64 */
            trackUntilTs: null | number | string;
            /** Format: int32 */
            trackDurationSec: null | number | string;
            /** Format: int64 */
            lastSampleTs: null | number | string;
        };
        TagDiagnosticsSnapshot: {
            /** Format: int32 */
            tagId: number | string;
            tagName: string;
            tagKind: string;
            description: null | string;
            /** Format: int32 */
            deviceId: null | number | string;
            deviceName: null | string;
            protocol: null | string;
            address: null | string;
            dataType: string;
            /** Format: double */
            scale: number | string;
            /** Format: double */
            offset: number | string;
            unit: null | string;
            /** Format: int32 */
            scanPeriodMs: null | number | string;
            archiveMode: string;
            /** Format: int32 */
            archivePeriodSec: number | string;
            /** Format: double */
            deadband: number | string;
            expression: null | string;
            /** Format: double */
            rawValue: null | number | string;
            rawText: null | string;
            /** Format: double */
            value: null | number | string;
            text: null | string;
            quality: null | string;
            error: null | string;
            /** Format: double */
            lastReadDurationMs: null | number | string;
            /** Format: int64 */
            lastUpdateTs: null | number | string;
            /** Format: int64 */
            lastArchiveTs: null | number | string;
            stale: boolean;
            /** Format: int64 */
            ageMs: null | number | string;
            session: components["schemas"]["TagDiagnosticsSession"];
            webPush: components["schemas"]["TagDiagnosticsWebPush"];
            archive: components["schemas"]["TagDiagnosticsArchiveState"];
            alarm: components["schemas"]["TagDiagnosticsAlarmState"];
            stages: components["schemas"]["TagDiagnosticsStage"][];
            samples: components["schemas"]["TagDiagnosticsSample"][];
            faults: components["schemas"]["TagDiagnosticsFaultSummary"];
            /** Format: int64 */
            generatedAtTs: number | string;
        };
        TagDiagnosticsStage: {
            key: string;
            status: string;
            summary: string;
            detail?: null | string;
            /** Format: int64 */
            ts?: null | number | string;
        };
        TagDiagnosticsTrackRequest: {
            /** Format: int32 */
            durationSec?: null | number | string;
        };
        TagDiagnosticsWebPush: {
            /** Format: int32 */
            subscribers: number | string;
            subscribed: boolean;
            lastStatus: null | string;
            /** Format: int64 */
            lastPushTs: null | number | string;
            /** Format: int64 */
            lastAttemptTs: null | number | string;
            lastError: null | string;
        };
        /** @enum {unknown} */
        TagKind: "Physical" | "Calculated" | "Derived";
        /** @enum {unknown} */
        TagQuality: "Good" | "Bad" | "CommFailure" | "Uncertain";
        TagRebindRequest: {
            /** Format: int32 */
            targetTagId: number | string;
        };
        TagRebindResult: {
            /** Format: int32 */
            screens: number | string;
            /** Format: int32 */
            templates: number | string;
            /** Format: int32 */
            alarmRules: number | string;
            /** Format: int32 */
            sequences: number | string;
            /** Format: int32 */
            recipes: number | string;
            publishedScreens: components["schemas"]["TagUsageRef"][];
            /** Format: int32 */
            replaced?: number | string;
        };
        TagRequest: {
            /** Format: int32 */
            deviceId: number | string;
            name: string;
            description: null | string;
            area: components["schemas"]["TagArea"];
            /** Format: int32 */
            address: number | string;
            dataType: components["schemas"]["TagDataType"];
            /** Format: double */
            scale: number | string;
            /** Format: double */
            offset: number | string;
            unit: null | string;
            writable: boolean;
            archiveMode: components["schemas"]["ArchiveMode"];
            /** Format: double */
            deadband: number | string;
            /** Format: int32 */
            archivePeriodSec: number | string;
            /** Format: double */
            minValue: null | number | string;
            /** Format: double */
            maxValue: null | number | string;
            /**
             * Format: int32
             * @default 1
             */
            dbNumber: number | string;
            /**
             * Format: int32
             * @default 0
             */
            bitOffset: number | string;
            /** @default  */
            nodeId: string;
            /** Format: int32 */
            scanRateMs?: null | number | string;
            /**
             * Format: int32
             * @default 0
             */
            textLength: number | string;
            /** Format: int64 */
            revision?: null | number | string;
        };
        TagUsageComponent: {
            nodeId: string;
            nodeType: string;
            nodeText: null | string;
            field: string;
        };
        TagUsageLayoutRef: {
            /** Format: int32 */
            id: number | string;
            name: string;
            publishedName: null | string;
            inDraft: boolean;
            inPublished: boolean;
            screenIds: (number | string)[];
        };
        TagUsageRef: {
            category: string;
            /** Format: int32 */
            id: number | string;
            name: string;
            detail: null | string;
            editable: boolean;
            /** @default false */
            requiresRepublish: boolean;
            components?: null | components["schemas"]["TagUsageComponent"][];
        };
        TagUsageView: {
            /** Format: int32 */
            tagId: number | string;
            tagName: string;
            references: components["schemas"]["TagUsageRef"][];
            unreadable: boolean;
            layouts?: null | components["schemas"]["TagUsageLayoutRef"][];
        };
        TagValue: {
            /** Format: int32 */
            tagId: number | string;
            /** Format: double */
            value: number | string;
            quality: components["schemas"]["TagQuality"];
            /** Format: int64 */
            ts: number | string;
            /** Format: int64 */
            sourceTs?: null | number | string;
            error?: null | string;
            /** Format: int64 */
            definitionRevision?: null | number | string;
            text?: null | string;
            /** @default false */
            simulated: boolean;
            dataType?: null | components["schemas"]["TagDataType"];
            unit?: null | string;
            source?: null | string;
            /** Format: int64 */
            sequence?: null | number | string;
            /** Format: int64 */
            sourceGeneration?: null | number | string;
            isText?: boolean;
        };
        /**
         * @default Capture
         * @enum {unknown}
         */
        TraceabilityAttemptKind: "Capture" | "Retry" | "ReplyRetry" | "Rework" | "Retest";
        TraceabilityAttemptPageResponse: {
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            page: number | string;
            /** Format: int32 */
            pageSize: number | string;
            items: components["schemas"]["TraceabilityAttemptResponse"][];
            nextCursor?: null | string;
            /** @default false */
            hasMore: boolean;
        };
        TraceabilityAttemptResponse: {
            /** Format: uuid */
            id: string;
            /** Format: int32 */
            jobId: number | string;
            jobName: string;
            /** Format: int32 */
            areaId: number | string;
            /** Format: int32 */
            deviceId: null | number | string;
            sn: null | string;
            /** Format: date-time */
            startedAt: string;
            /** Format: date-time */
            closedAt: null | string;
            /** Format: int32 */
            reply: number | string;
            acknowledged: boolean;
            failureKind: components["schemas"]["TraceabilityFailureKind"];
            awaitingPlc: boolean;
            /** Format: int64 */
            duplicateOfRecordId: null | number | string;
            /** Format: int32 */
            windowDays: null | number | string;
            error: null | string;
            /** @default  */
            cycleNo: string;
            /** @default  */
            rawSn: string;
            /** @default  */
            normalizedSn: string;
            /** @default  */
            snPath: string;
            kind?: components["schemas"]["TraceabilityAttemptKind"];
            /** Format: uuid */
            retryOfAttemptId?: null | string;
            /** Format: int64 */
            retryOfRecordId?: null | number | string;
            /** Format: int64 */
            recordId?: null | number | string;
            /**
             * Format: int32
             * @default 0
             */
            retryCount: number | string;
            /** @default  */
            reason: string;
        };
        TraceabilityDiagnosis: {
            state: string;
            reason: string;
            /** Format: int64 */
            lastEventTs: null | number | string;
            lastEventTitle: null | string;
            lastEventDetail: null | string;
            /** Format: int32 */
            jobId: null | number | string;
            jobName: null | string;
            suggestedArea: null | string;
            suggestedSignal: null | string;
            facts: components["schemas"]["TraceabilityDiagnosisFact"][];
        };
        TraceabilityDiagnosisFact: {
            kind: string;
            state: string;
            jobName: null | string;
            /** Format: int64 */
            ts: number | string;
            title: null | string;
            detail: null | string;
            outcome: null | components["schemas"]["TraceabilityOutcome"];
        };
        /** @enum {unknown} */
        TraceabilityFailureKind: "None" | "MissingSn" | "Duplicate" | "ReadFailed" | "AwaitingPlc" | "PersistenceFailed" | "Interrupted" | "Other";
        TraceabilityField: {
            name: string;
            /** Format: int32 */
            tagId: number | string;
            outcomeMapping?: null | components["schemas"]["TraceabilityOutcomeMapping"];
        };
        TraceabilityHistoryBatch: {
            state: string;
            reason: string;
            batchNumber: null | string;
            unitName: null | string;
            recipeName: null | string;
            /** Format: int32 */
            recipeVersion: null | number | string;
            status: null | string;
            /** Format: int64 */
            startedTs: null | number | string;
            /** Format: int64 */
            endedTs: null | number | string;
        };
        TraceabilityHistoryBinding: {
            sn: string;
            batchNo: string;
            product: string;
            active: boolean;
            source: string;
            /** Format: int32 */
            areaId: number | string;
        };
        TraceabilityHistoryEvent: {
            eventKey: string;
            type: string;
            /** Format: int64 */
            ts: number | string;
            title: string;
            detail: null | string;
            /** Format: int64 */
            recordId: null | number | string;
            /** Format: uuid */
            attemptId: null | string;
            /** Format: int32 */
            inspectionId: null | number | string;
            /** Format: int32 */
            dispositionId: null | number | string;
            /** Format: int32 */
            jobId: number | string;
            jobName: string;
            outcome: null | components["schemas"]["TraceabilityOutcome"];
            runKind: null | string;
            failureKind: null | string;
            status: null | string;
            source: null | string;
        };
        TraceabilityHistoryPage: {
            hasMore: boolean;
            /** Format: int64 */
            nextBeforeTs: null | number | string;
            nextBeforeType: null | string;
            nextBeforeEventKey: null | string;
            /** Format: int64 */
            rangeStartTs: null | number | string;
            /** Format: int64 */
            rangeEndTs: null | number | string;
            /** Format: int32 */
            limit: number | string;
        };
        TraceabilityHistoryResponse: {
            sn: string;
            binding: null | components["schemas"]["TraceabilityHistoryBinding"];
            batch: components["schemas"]["TraceabilityHistoryBatch"];
            events: components["schemas"]["TraceabilityHistoryEvent"][];
            page: components["schemas"]["TraceabilityHistoryPage"];
            diagnosis: components["schemas"]["TraceabilityDiagnosis"];
        };
        TraceabilityJobRequest: {
            name: string;
            enabled: boolean;
            /** Format: int32 */
            triggerTagId: number | string;
            snSource: components["schemas"]["TraceabilitySnSource"];
            snFormat: components["schemas"]["TraceabilitySnFormat"];
            snTagIds: null | (number | string)[];
            fields: null | components["schemas"]["TraceabilityField"][];
            /**
             * Format: int32
             * @default 300
             */
            scanExpirySeconds: number | string;
            /**
             * Format: int64
             * @default 0
             */
            revision: number | string;
            scanner?: null | components["schemas"]["TraceabilityScannerOptions"];
            /** @default false */
            duplicateCheckEnabled: boolean;
            /**
             * Format: int32
             * @default 10
             */
            duplicateCheckWindowDays: number | string;
            /** @default false */
            allowSimulated: boolean;
            /** Format: int32 */
            cycleTagId?: null | number | string;
        };
        TraceabilityJobResponse: {
            /** Format: int32 */
            id: number | string;
            name: string;
            enabled: boolean;
            /** Format: int32 */
            triggerTagId: number | string;
            snSource: components["schemas"]["TraceabilitySnSource"];
            snFormat: components["schemas"]["TraceabilitySnFormat"];
            snTagIds: (number | string)[];
            fields: components["schemas"]["TraceabilityField"][];
            /** Format: int32 */
            scanExpirySeconds: number | string;
            duplicateCheckEnabled: boolean;
            /** Format: int64 */
            revision: number | string;
            canConfigure: boolean;
            canScan: boolean;
            status: components["schemas"]["TraceabilityStatus"];
            scanner: components["schemas"]["TraceabilityScannerOptions"];
            scannerStatus: components["schemas"]["TraceabilityScannerStatus"];
            /** Format: int32 */
            duplicateCheckWindowDays: number | string;
            warning: null | string;
            /** @default false */
            allowSimulated: boolean;
            /** Format: int32 */
            cycleTagId?: null | number | string;
        };
        TraceabilityJobVersionResponse: {
            /** Format: int32 */
            jobId: number | string;
            /** Format: int64 */
            revision: number | string;
            /** Format: date-time */
            createdAt: string;
            createdBy: string;
            snapshot: components["schemas"]["JsonElement"];
        };
        TraceabilityManualRecordPageResponse: {
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            page: number | string;
            /** Format: int32 */
            pageSize: number | string;
            items: components["schemas"]["TraceabilityManualRecordResponse"][];
            nextCursor?: null | string;
            /** @default false */
            hasMore: boolean;
        };
        TraceabilityManualRecordRequest: {
            sn: string;
            /** Format: int32 */
            jobId: number | string;
            /** Format: int64 */
            ts: number | string;
            values: null | components["schemas"]["TraceabilityValue"][];
            outcome?: components["schemas"]["TraceabilityOutcome"];
            /** @default Manual */
            source: string;
            /** @default  */
            reason: string;
            /** Format: int64 */
            originalRecordId?: null | number | string;
            /** Format: uuid */
            attemptId?: null | string;
            cycleNo?: null | string;
        };
        TraceabilityManualRecordResponse: {
            /** Format: int64 */
            id: number | string;
            /** Format: int64 */
            originalRecordId: null | number | string;
            /** Format: uuid */
            attemptId: null | string;
            /** Format: int32 */
            jobId: number | string;
            jobName: string;
            sn: string;
            /** Format: date-time */
            capturedAt: string;
            outcome: components["schemas"]["TraceabilityOutcome"];
            values: components["schemas"]["TraceabilityValue"][];
            source: string;
            reason: string;
            operatorUserId: string;
            operator: string;
            /** Format: date-time */
            createdAt: string;
            /** @default  */
            rawSn: string;
            /** @default  */
            normalizedSn: string;
            cycleNo?: null | string;
        };
        /** @enum {unknown} */
        TraceabilityOutcome: "NotEvaluated" | "Passed" | "Failed" | "Unknown";
        TraceabilityOutcomeMapping: {
            /** Format: double */
            passValue: number | string;
            /** Format: double */
            failValue: number | string;
        };
        TraceabilityPendingScanResponse: {
            /** Format: int32 */
            jobId: number | string;
            jobName: string;
            /** Format: int32 */
            areaId: number | string;
            sn: string;
            /** Format: date-time */
            expiresAt: string;
            runKind: components["schemas"]["TraceabilityRunKind"];
            /** Format: int64 */
            originalRecordId: null | number | string;
            triggerTagName: string;
            cycleNo?: null | string;
            /** @default  */
            rawSn: string;
        };
        TraceabilityRecordPageResponse: {
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            page: number | string;
            /** Format: int32 */
            pageSize: number | string;
            items: components["schemas"]["TraceabilityRecordResponse"][];
            nextCursor?: null | string;
            /** @default false */
            hasMore: boolean;
        };
        TraceabilityRecordResponse: {
            /** Format: int64 */
            id: number | string;
            /** Format: int32 */
            jobId: number | string;
            jobName: string;
            sn: string;
            /** Format: date-time */
            capturedAt: string;
            /** Format: int64 */
            sampledAt: null | number | string;
            acknowledged: boolean;
            outcome: components["schemas"]["TraceabilityOutcome"];
            values: components["schemas"]["TraceabilityValue"][];
            /** @default false */
            simulated: boolean;
            /**
             * Format: int64
             * @default 0
             */
            jobRevision: number | string;
            snSource?: null | components["schemas"]["TraceabilitySnSource"];
            runKind?: components["schemas"]["TraceabilityRunKind"];
            /** Format: int64 */
            originalRecordId?: null | number | string;
            /**
             * Format: int32
             * @default 1
             */
            occurrenceCount: number | string;
            /** @default  */
            cycleNo: string;
            /** @default  */
            rawSn: string;
            /** @default  */
            normalizedSn: string;
            /** @default  */
            snPath: string;
        };
        /**
         * @default Normal
         * @enum {unknown}
         */
        TraceabilityRunKind: "Normal" | "Rework" | "Retest";
        /** @enum {unknown} */
        TraceabilityScanEncoding: "Utf8" | "Ascii";
        TraceabilityScannerOptions: {
            tcpMode?: components["schemas"]["TraceabilityTcpMode"];
            host?: string;
            /** Format: int32 */
            port?: number | string;
            serialPort?: string;
            /** Format: int32 */
            baudRate?: number | string;
            /** Format: int32 */
            dataBits?: number | string;
            parity?: components["schemas"]["SerialParity"];
            stopBits?: components["schemas"]["SerialStopBits"];
            terminator?: components["schemas"]["TraceabilityScanTerminator"];
            encoding?: components["schemas"]["TraceabilityScanEncoding"];
            allowedSources?: string[];
        };
        TraceabilityScannerStatus: {
            state: string;
            error?: null | string;
        };
        TraceabilityScanRequest: {
            sn: string;
            runKind?: components["schemas"]["TraceabilityRunKind"];
            /** Format: int64 */
            originalRecordId?: null | number | string;
            cycleNo?: null | string;
        };
        /** @enum {unknown} */
        TraceabilityScanTerminator: "CrLf" | "Lf" | "Cr";
        /** @enum {unknown} */
        TraceabilitySnFormat: "Numeric" | "AsciiLowByteFirst" | "AsciiHighByteFirst";
        /** @enum {unknown} */
        TraceabilitySnSource: "Plc" | "WebScan" | "Tcp" | "Serial";
        TraceabilityStatus: {
            /** Format: int32 */
            jobId: number | string;
            state: string;
            pendingSn: null | string;
            /** Format: int64 */
            scanExpiresTs: null | number | string;
            /** Format: int32 */
            reply: null | number | string;
            error: null | string;
            runKind?: components["schemas"]["TraceabilityRunKind"];
            /** Format: int64 */
            originalRecordId?: null | number | string;
            cycleNo?: null | string;
            rawSn?: null | string;
        };
        /** @enum {unknown} */
        TraceabilityTcpMode: "Client" | "Server";
        TraceabilityValue: {
            name: string;
            /** Format: int32 */
            tagId: number | string;
            /** Format: double */
            value: number | string;
            unit: null | string;
            outcome?: null | components["schemas"]["TraceabilityOutcome"];
            /** Format: int64 */
            ts?: null | number | string;
            /** Format: int64 */
            sourceTs?: null | number | string;
            quality?: null | components["schemas"]["TagQuality"];
            simulated?: null | boolean;
        };
        TrendAdvisory: {
            /** Format: int32 */
            tagId: number | string;
            code: string;
            level: string;
            summary: string;
            evidence: {
                [key: string]: number | string;
            };
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
        };
        TrendBaselineBatch: {
            batchNumber: string;
            /** Format: int32 */
            samples: number | string;
            /** Format: double */
            mean: number | string;
            /** Format: double */
            stdDev: number | string;
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
        };
        TrendDriftReport: {
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            /** Format: int32 */
            baselineHours: number | string;
            /** Format: int32 */
            recentHours: number | string;
            tags: components["schemas"]["TrendDriftTag"][];
            advisories: components["schemas"]["TrendAdvisory"][];
        };
        TrendDriftTag: {
            /** Format: int32 */
            tagId: number | string;
            /** Format: int32 */
            baselineSamples: number | string;
            /** Format: double */
            baselineMean: null | number | string;
            /** Format: double */
            baselineStdDev: null | number | string;
            /** Format: int32 */
            baselineBatches: number | string;
            /** Format: double */
            recentMean: null | number | string;
            /** Format: double */
            recentSlopePerHour: null | number | string;
            /** Format: double */
            recentMaxRatePerMinute: null | number | string;
            /** Format: double */
            zScore: null | number | string;
            /** Format: int64 */
            sustainedOutMs: number | string;
            batches: components["schemas"]["TrendBaselineBatch"][];
        };
        TrendDriftValidationReport: {
            /** Format: int32 */
            windows: number | string;
            /** Format: int32 */
            advisories: number | string;
            /** Format: int32 */
            confirmedByAlarm: number | string;
            /** Format: int32 */
            unconfirmed: number | string;
            /** Format: double */
            potentialFalsePositiveRate: null | number | string;
            note: string;
            items: components["schemas"]["TrendDriftValidationWindow"][];
        };
        TrendDriftValidationWindow: {
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            /** Format: int32 */
            advisories: number | string;
            /** Format: int32 */
            confirmedByAlarm: number | string;
            /** Format: int32 */
            unconfirmed: number | string;
        };
        UserCreateRequest: {
            userName: string;
            password: string;
            displayName: string;
            role: components["schemas"]["UserRole"];
            enabled: boolean;
        };
        /** @enum {unknown} */
        UserRole: "Viewer" | "Operator" | "Admin" | "None";
        UserUpdateRequest: {
            displayName: string;
            role: components["schemas"]["UserRole"];
            enabled: boolean;
        };
        WorkOrderCompletionReviewView: {
            /** Format: int32 */
            workOrderId: number | string;
            number: string;
            title: string;
            /** Format: int32 */
            assetId: null | number | string;
            /** Format: int32 */
            deviceId: null | number | string;
            /** Format: int32 */
            areaId: number | string;
            type: components["schemas"]["WorkOrderType"];
            status: components["schemas"]["WorkOrderStatus"];
            priority: components["schemas"]["WorkOrderPriority"];
            faultCode: string;
            description: string;
            /** Format: int64 */
            startedTs: null | number | string;
            /** Format: int64 */
            completedTs: null | number | string;
            /** Format: int32 */
            downtimeMinutes: number | string;
            /** Format: int32 */
            elapsedMinutes: null | number | string;
            reason: string;
            resolution: string;
            assignee: string;
            reporter: string;
            consumables: components["schemas"]["WorkOrderConsumableView"][];
            isRecurrence: boolean;
            /** Format: int32 */
            recurrenceCount: number | string;
            previousOrders: components["schemas"]["WorkOrderRecurrenceView"][];
        };
        WorkOrderConsumableView: {
            /** Format: int64 */
            ts: number | string;
            /** Format: int32 */
            partId: number | string;
            partCode: string;
            partName: string;
            specification: string;
            unit: string;
            /** Format: double */
            quantity: number | string;
            operator: string;
            note: string;
            requestNo: null | string;
        };
        WorkOrderPartIssueResult: {
            /** Format: int32 */
            partId: number | string;
            /** Format: double */
            stock: number | string;
            /** Format: double */
            balanceAfter: number | string;
            requestNo: string;
            /** Format: int32 */
            movementId: number | string;
            reused: boolean;
        };
        WorkOrderPartRequest: {
            /** Format: int32 */
            partId: number | string;
            /** Format: double */
            quantity: number | string;
            note: null | string;
            requestNo?: null | string;
            bizNo?: null | string;
        };
        /** @enum {unknown} */
        WorkOrderPriority: "Low" | "Normal" | "High" | "Urgent";
        WorkOrderRecurrenceView: {
            /** Format: int32 */
            workOrderId: number | string;
            number: string;
            title: string;
            faultCode: string;
            resolution: string;
            /** Format: int32 */
            downtimeMinutes: number | string;
            /** Format: int64 */
            completedTs: null | number | string;
            /** Format: int32 */
            daysBetween: null | number | string;
        };
        WorkOrderRequest: {
            title: string;
            /** Format: int32 */
            assetId: null | number | string;
            /** Format: int32 */
            deviceId: null | number | string;
            /** Format: int32 */
            areaId: null | number | string;
            type: components["schemas"]["WorkOrderType"];
            priority: components["schemas"]["WorkOrderPriority"];
            description: null | string;
            assignee: null | string;
            reporter: null | string;
            /** Format: int64 */
            plannedStartTs: null | number | string;
            /** Format: int64 */
            plannedEndTs: null | number | string;
            /** Format: int32 */
            planId?: null | number | string;
            faultCode?: null | string;
        };
        /** @enum {unknown} */
        WorkOrderStatus: "Open" | "InProgress" | "OnHold" | "Completed" | "Cancelled";
        WorkOrderStatusRequest: {
            status: components["schemas"]["WorkOrderStatus"];
            resolution: null | string;
            /** Format: int32 */
            downtimeMinutes: null | number | string;
            note: null | string;
            restoreStatus?: null | components["schemas"]["AssetStatus"];
        };
        /** @enum {unknown} */
        WorkOrderType: "Corrective" | "Preventive" | "Inspection" | "Improvement";
    };
    responses: never;
    parameters: never;
    requestBodies: never;
    headers: never;
    pathItems: never;
}
export type $defs = Record<string, never>;
export interface operations {
    DesktopClientHeartbeat: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["DesktopClientHeartbeatRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DesktopClientHeartbeatResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    DesktopClientList: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DesktopClientSnapshot"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetSiteInfo: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SiteInfoResponse"];
                };
            };
        };
    };
    CreateDemoSession: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SessionResponse"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    CompareCalculatedTagHistory: {
        parameters: {
            query?: {
                id?: number | string;
                from?: number | string;
                to?: number | string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["CalculatedTagRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CalculationCompareResult"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetCSharpScriptCapabilities: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CSharpScriptCapabilitiesResponse"];
                };
            };
        };
    };
    CompileCSharpScript: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["CalcJobRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CSharpScriptCheckResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Service Unavailable */
            503: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Gateway Timeout */
            504: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    PreviewCSharpScript: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["CalcJobRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CSharpScriptCheckResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Service Unavailable */
            503: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Gateway Timeout */
            504: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    CompileCSharpLibrary: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["ScriptLibraryCompileRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CSharpScriptCheckResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Service Unavailable */
            503: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Gateway Timeout */
            504: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    ListCalcJobExecutions: {
        parameters: {
            query?: {
                take?: number | string;
            };
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CalcJobExecution"][];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    CompareCalcJobHistory: {
        parameters: {
            query?: {
                id?: number | string;
                from?: number | string;
                to?: number | string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["CalcJobRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CalculationCompareResult"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    AcknowledgeScriptWrites: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    ListCalculationExplanations: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CalculationExplanation"][];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetCalculationExplanation: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                tagId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CalculationExplanationDetail"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetCalculationExplanationVersions: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                tagId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CalculationExplanation"][];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    ListShiftSettlements: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ShiftSettlement"][];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    SettleShift: {
        parameters: {
            query?: {
                atTs?: number | string;
                note?: string;
            };
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ShiftSettlement"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetShiftSettlement: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                settlementId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ShiftSettlement"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    RecomputeShiftSettlement: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                settlementId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ShiftSettlementRecomputeResult"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    CompareShiftSettlementFormula: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                settlementId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ShiftSettlementCompareResult"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetTraceabilityRecords: {
        parameters: {
            query?: {
                sn?: string;
                cycleNo?: string;
                jobId?: number | string;
                from?: number | string;
                to?: number | string;
                page?: number | string;
                pageSize?: number | string;
                limit?: number | string;
                cursor?: string;
                outcome?: components["schemas"]["TraceabilityOutcome"];
                includeSimulated?: boolean;
                duplicateOnly?: boolean;
                repeatedOnly?: boolean;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TraceabilityRecordPageResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Too Many Requests */
            429: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Service Unavailable */
            503: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    GetTraceabilityAttempts: {
        parameters: {
            query?: {
                sn?: string;
                cycleNo?: string;
                jobId?: number | string;
                deviceId?: number | string;
                from?: number | string;
                to?: number | string;
                kind?: components["schemas"]["TraceabilityFailureKind"];
                attemptId?: string;
                pendingOnly?: boolean;
                page?: number | string;
                pageSize?: number | string;
                limit?: number | string;
                cursor?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TraceabilityAttemptPageResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Too Many Requests */
            429: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Service Unavailable */
            503: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    GetTraceabilityHistory: {
        parameters: {
            query?: {
                from?: number | string;
                to?: number | string;
                beforeTs?: number | string;
                beforeType?: string;
                beforeEventKey?: string;
                limit?: number | string;
            };
            header?: never;
            path: {
                sn: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TraceabilityHistoryResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    GetTraceabilityManualRecords: {
        parameters: {
            query?: {
                sn?: string;
                cycleNo?: string;
                jobId?: number | string;
                from?: number | string;
                to?: number | string;
                page?: number | string;
                pageSize?: number | string;
                limit?: number | string;
                cursor?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TraceabilityManualRecordPageResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Too Many Requests */
            429: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Service Unavailable */
            503: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    ListAuditDeadLetters: {
        parameters: {
            query?: {
                includeResolved?: boolean;
                take?: number | string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["AuditDeadLetter"][];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    ReplayAuditDeadLetter: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: {
            content: {
                "application/json": null | components["schemas"]["AuditDeadLetterReplayRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["AuditDeadLetterReplayResult"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    aiFieldShiftDowntime: {
        parameters: {
            query?: {
                lineId?: number | string;
                areaId?: number | string;
                shiftId?: number | string;
                at?: string;
                top?: number | string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["AiShiftDowntimeAnswer"];
                };
            };
        };
    };
    aiFieldAlarmContext: {
        parameters: {
            query?: {
                alarmId?: number | string;
                windowMinutes?: number | string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["AiAlarmContextAnswer"];
                };
            };
        };
    };
    aiFieldSnNg: {
        parameters: {
            query?: {
                sn?: string;
                jobId?: number | string;
                from?: string;
                to?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["AiSnNgAnswer"];
                };
            };
        };
    };
    GetSystemHealthOverview: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SystemHealthOverview"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    ExportSystemHealthReport: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SystemHealthReport"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
}
