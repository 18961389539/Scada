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
        /** Get C# script availability and execution limits */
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
        /** Query permitted captures by SN, time, job and saved inspection outcome. */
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
        /** Query failed capture attempts and PLC-pending attempts without a stored record. */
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
        /** Query manual traceability records, which never overwrite automatic captures. */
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
    "/api/v1/realtime": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** 当前值（查询参数） */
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
        /** 当前值（批量） */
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
    "/api/v1/commands": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** 下发控制（走现场控制闭环） */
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
                    "application/json": components["schemas"]["CreateKeyRequest"];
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
        AccessRoleRequest: {
            name: string;
            description: null | string;
            permissions: string[];
        };
        AccessView: {
            global: string[];
            areas: components["schemas"]["AccessAreaView"][];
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
        AlarmLevel: "Info" | "Warning" | "Critical" | null;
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
        /**
         * @default Hold
         * @enum {unknown}
         */
        BadQualityPolicy: "Hold" | "Skip" | "Zero";
        /** @enum {unknown} */
        ByteOrder: "ABCD" | "BADC" | "CDAB" | "DCBA";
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
        };
        GatewayAssignmentRequest: {
            /** Format: int32 */
            gatewayId: null | number | string;
            /** Format: int32 */
            expectedGatewayId?: null | number | string;
            /** Format: int64 */
            expectedDisabledSinceTs?: null | number | string;
        };
        /** @enum {unknown} */
        GatewayCommandOutcome: "Confirmed" | "Failed" | "NotSent" | "Unknown";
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
        HandoverAcceptRequest: {
            /** Format: int64 */
            version: number | string;
            note: null | string;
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
        HistorySeries: {
            /** Format: int32 */
            tagId?: number | string;
            points?: components["schemas"]["HistoryPoint"][];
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
            dependencies?: components["schemas"]["IndustryPackDependency"][];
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
        KioskPlaylistAckRequest: {
            /** Format: int64 */
            revision?: number | string;
        };
        KioskPlaylistAckView: {
            /** Format: int32 */
            id: number | string;
            /** Format: int64 */
            ackRevision: number | string;
            /** Format: int64 */
            ackTs: number | string;
            ackBy: string;
        };
        KioskPlaylistRequest: {
            name?: null | string;
            screenIds?: null | (number | string)[];
            /** Format: int32 */
            intervalSeconds?: number | string;
            monitorOnly?: boolean;
            /** Format: int64 */
            revision?: null | number | string;
        };
        LicenseActivateRequest: {
            code: string;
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
        };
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
        QualityResult: "Passed" | "Failed" | "Rework" | "Scrap" | null;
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
        };
        /** @enum {unknown} */
        ReportPeriod: "Shift" | "Day" | "Month";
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
        };
        /** @enum {unknown} */
        SpcChartType: "Individuals" | "XbarR";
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
        /** @enum {unknown} */
        TagKind: "Physical" | "Calculated" | "Derived";
        /** @enum {unknown} */
        TagQuality: "Good" | "Bad" | "CommFailure" | "Uncertain" | null;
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
        TraceabilityAttemptPageResponse: {
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            page: number | string;
            /** Format: int32 */
            pageSize: number | string;
            items: components["schemas"]["TraceabilityAttemptResponse"][];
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
        };
        /** @enum {unknown} */
        TraceabilityOutcome: "NotEvaluated" | "Passed" | "Failed" | "Unknown" | null;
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
        WorkOrderPartRequest: {
            /** Format: int32 */
            partId: number | string;
            /** Format: double */
            quantity: number | string;
            note: null | string;
        };
        /** @enum {unknown} */
        WorkOrderPriority: "Low" | "Normal" | "High" | "Urgent";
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
    GetTraceabilityRecords: {
        parameters: {
            query?: {
                sn?: string;
                jobId?: number | string;
                from?: number | string;
                to?: number | string;
                page?: number | string;
                pageSize?: number | string;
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
                content?: never;
            };
        };
    };
    GetTraceabilityAttempts: {
        parameters: {
            query?: {
                sn?: string;
                jobId?: number | string;
                deviceId?: number | string;
                from?: number | string;
                to?: number | string;
                kind?: components["schemas"]["TraceabilityFailureKind"];
                attemptId?: string;
                pendingOnly?: boolean;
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
                    "application/json": components["schemas"]["TraceabilityAttemptPageResponse"];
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
        };
    };
    GetTraceabilityManualRecords: {
        parameters: {
            query?: {
                sn?: string;
                jobId?: number | string;
                from?: number | string;
                to?: number | string;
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
                    "application/json": components["schemas"]["TraceabilityManualRecordPageResponse"];
                };
            };
        };
    };
}
