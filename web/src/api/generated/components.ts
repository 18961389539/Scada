// 由 scripts/generate-api-types.mjs 从 /openapi/v1.json 生成，请勿手改。

export interface components {
    schemas: {
        AcceptanceCaseDefinitionView: {
            key: string;
            phase: string;
            category: string;
            title: string;
            description: string;
            kind: string;
            expected: string;
        };
        AcceptanceCaseItemView: {
            /** Format: int32 */
            id: number | string;
            caseKey: string;
            category: string;
            title: string;
            description: string;
            kind: string;
            phase: string;
            environment: string;
            expected: string;
            status: string;
            actual: string;
            note: string;
            executor: null | string;
            /** Format: int64 */
            executedTs: null | number | string;
            writeTestId: null | string;
            evidence: components["schemas"]["AcceptanceEvidenceView"][];
            findings: components["schemas"]["AcceptanceFindingView"][];
        };
        AcceptanceCaseRecordRequest: {
            status: null | string;
            actual: null | string;
            note: null | string;
            writeTestId?: null | string;
        };
        AcceptanceCaseRunSummary: {
            id: string;
            phase: string;
            environment: string;
            status: string;
            locked: boolean;
            title: string;
            productVersion: string;
            configVersion: string;
            createdBy: string;
            /** Format: int64 */
            createdTs: number | string;
            /** Format: int64 */
            signedTs: null | number | string;
            /** Format: int32 */
            totalCases: number | string;
            /** Format: int32 */
            passed: number | string;
            /** Format: int32 */
            failed: number | string;
            /** Format: int32 */
            notExecuted: number | string;
            /** Format: int32 */
            openFindings: number | string;
        };
        AcceptanceCaseRunView: {
            id: string;
            phase: string;
            environment: string;
            status: string;
            locked: boolean;
            title: string;
            note: string;
            productVersion: string;
            configVersion: string;
            configContentHash: string;
            planSha256: string;
            acceptanceReportId: null | string;
            createdBy: string;
            /** Format: int64 */
            createdTs: number | string;
            updatedBy: string;
            /** Format: int64 */
            updatedTs: number | string;
            /** Format: int64 */
            signedTs: null | number | string;
            signatureHash: null | string;
            /** Format: int64 */
            lockedTs: null | number | string;
            scanFileName: null | string;
            scanContentType: null | string;
            scanSha256: null | string;
            /** Format: int64 */
            scanUploadedTs: null | number | string;
            scanUploadedBy: null | string;
            hasScan: boolean;
            readiness: components["schemas"]["AcceptanceRunReadinessView"];
            counts: components["schemas"]["AcceptanceRunCountsView"];
            cases: components["schemas"]["AcceptanceCaseItemView"][];
            findings: components["schemas"]["AcceptanceFindingView"][];
            signoffs: components["schemas"]["AcceptanceSignoffView"][];
        };
        AcceptanceEvidenceRequest: {
            kind: null | string;
            fileName: null | string;
            contentType: null | string;
            contentBase64: null | string;
            summary: null | string;
            /** @default false */
            simulated: boolean;
            sourceRecordId?: null | string;
        };
        AcceptanceEvidenceView: {
            /** Format: int32 */
            id: number | string;
            runId: string;
            /** Format: int32 */
            caseId: null | number | string;
            caseKey: null | string;
            kind: string;
            fileName: string;
            contentType: string;
            sha256: string;
            /** Format: int64 */
            sizeBytes: number | string;
            hasContent: boolean;
            simulated: boolean;
            summary: string;
            sourceRecordId: null | string;
            recordedBy: string;
            /** Format: int64 */
            recordedTs: number | string;
        };
        AcceptanceFindingCreateRequest: {
            /** Format: int32 */
            caseId: null | number | string;
            severity: null | string;
            title: null | string;
            description: null | string;
            owner: null | string;
        };
        AcceptanceFindingView: {
            /** Format: int32 */
            id: number | string;
            runId: string;
            /** Format: int32 */
            caseId: null | number | string;
            severity: string;
            title: string;
            description: string;
            status: string;
            owner: string;
            createdBy: string;
            /** Format: int64 */
            createdTs: number | string;
            closedBy: null | string;
            /** Format: int64 */
            closedTs: null | number | string;
            resolutionNote: null | string;
            retests: components["schemas"]["AcceptanceRetestView"][];
        };
        AcceptanceRetestCreateRequest: {
            result: null | string;
            note: null | string;
        };
        AcceptanceRetestView: {
            /** Format: int32 */
            id: number | string;
            /** Format: int32 */
            findingId: number | string;
            /** Format: int32 */
            attemptNo: number | string;
            result: string;
            note: string;
            retestedBy: string;
            /** Format: int64 */
            retestedTs: number | string;
        };
        AcceptanceRunCountsView: {
            /** Format: int32 */
            totalCases: number | string;
            /** Format: int32 */
            passed: number | string;
            /** Format: int32 */
            failed: number | string;
            /** Format: int32 */
            notExecuted: number | string;
            /** Format: int32 */
            pendingVerification: number | string;
            /** Format: int32 */
            notApplicable: number | string;
            /** Format: int32 */
            findings: number | string;
            /** Format: int32 */
            openFindings: number | string;
            /** Format: int32 */
            evidence: number | string;
            /** Format: int32 */
            signoffs: number | string;
        };
        AcceptanceRunCreateRequest: {
            phase: null | string;
            environment: null | string;
            title: null | string;
            note: null | string;
            acceptanceReportId?: null | string;
        };
        AcceptanceRunReadinessView: {
            ready: boolean;
            blockers: string[];
        };
        AcceptanceScanUploadRequest: {
            fileName: null | string;
            contentType: null | string;
            contentBase64: null | string;
        };
        AcceptanceSignoffCreateRequest: {
            signerRole: null | string;
            signerName: null | string;
            signerIdentity: null | string;
            signatureNote: null | string;
        };
        AcceptanceSignoffView: {
            /** Format: int32 */
            id: number | string;
            runId: string;
            signerRole: string;
            signerName: string;
            signerIdentity: string;
            signatureNote: string;
            signatureSha256: string;
            recordedBy: string;
            /** Format: int64 */
            signedTs: number | string;
        };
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
        AcknowledgeMaintenanceExceptionRequest: {
            note: null | string;
        };
        AckVisibleRequest: {
            note: null | string;
            /** Format: int32 */
            limit: null | number | string;
        };
        /** @enum {unknown} */
        AcquisitionPathKind: "Primary" | "Standby" | null;
        ActionAnomaly: {
            kind: string;
            severity: string;
            actionId: string;
            actionName: string;
            /** Format: int64 */
            detectedTs: number | string;
            title: string;
            detail: string;
            basis: string;
            /** Format: double */
            observedMs: null | number | string;
            /** Format: double */
            expectedMs: null | number | string;
            /** Format: double */
            deviationPct: null | number | string;
            /** Format: int32 */
            tagId?: null | number | string;
            relatedActionId?: null | string;
        };
        ActionBaselineEstablishRequest: {
            actionId: string;
            context: null | components["schemas"]["ActionOperatingContext"];
            samplesMs: null | (number | string)[];
            /** Format: double */
            standardMs?: null | number | string;
        };
        /** @enum {unknown} */
        ActionBaselineMatchLevel: "Exact" | "DeviceModelLoadCondition" | "DeviceModelCondition" | "DeviceModel" | "AnyForAction" | "Standard";
        ActionBaselineProfile: {
            actionId: string;
            actionName: string;
            context: components["schemas"]["ActionOperatingContext"];
            /** Format: double */
            baselineMs: number | string;
            /** Format: double */
            meanMs: number | string;
            /** Format: double */
            stdDevMs: number | string;
            /** Format: double */
            madMs: number | string;
            /** Format: double */
            p95Ms: number | string;
            /** Format: double */
            p99Ms: number | string;
            /** Format: int32 */
            sampleCount: number | string;
            /** Format: int32 */
            outlierCount: number | string;
            source: string;
            /** Format: int64 */
            establishedTs: number | string;
            /** Format: int64 */
            updatedTs: number | string;
            /** Format: double */
            standardMs?: null | number | string;
        };
        ActionBaselineRemoveResult: {
            removed: boolean;
        };
        ActionChangePoint: {
            /** Format: int32 */
            index: number | string;
            /** Format: int64 */
            ts: number | string;
            /** Format: double */
            beforeMs: number | string;
            /** Format: double */
            afterMs: number | string;
            /** Format: double */
            deltaMs: number | string;
            /** Format: double */
            deltaPct: number | string;
            /** Format: double */
            tStatistic: number | string;
        };
        ActionCondition: {
            /** Format: int32 */
            tagId: number | string;
            operator?: components["schemas"]["ActionConditionOperator"];
            /**
             * Format: double
             * @default 1
             */
            value: number | string;
            text?: null | string;
            isEdge?: boolean;
        };
        /**
         * @default Rising
         * @enum {unknown}
         */
        ActionConditionOperator: "Eq" | "Ne" | "Gt" | "Ge" | "Lt" | "Le" | "Rising" | "Falling";
        ActionDefinition: {
            id: string;
            name: string;
            startCondition: components["schemas"]["ActionCondition"];
            endCondition: components["schemas"]["ActionCondition"];
            /** Format: double */
            standardMs: number | string;
            /** Format: double */
            warningMs: number | string;
            /** Format: double */
            timeoutMs: number | string;
            /**
             * Format: int32
             * @default 1000
             */
            windowSize: number | string;
            /**
             * Format: int32
             * @default 0
             */
            sequence: number | string;
            /** Format: int32 */
            deviceId?: null | number | string;
            /** Format: int32 */
            areaId?: null | number | string;
            category?: components["schemas"]["ActionTimingCategory"];
            timeSource?: components["schemas"]["ActionTimeSource"];
            /**
             * Format: int32
             * @default 200
             */
            nominalPollIntervalMs: number | string;
            /**
             * Format: int32
             * @default 1000
             */
            idleGapThresholdMs: number | string;
            /** @default true */
            enabled: boolean;
            /**
             * Format: int64
             * @default 1
             */
            revision: number | string;
            /** Format: int64 */
            updatedTs?: null | number | string;
            deviceModel?: null | string;
        };
        ActionDegradationAnalyzeRequest: {
            definitions: components["schemas"]["ActionDefinition"][];
            records: components["schemas"]["ActionTimingRecord"][];
            baselines?: null | components["schemas"]["ActionBaselineProfile"][];
            factors?: null | components["schemas"]["ActionFactorSeries"][];
            contexts?: null | {
                [key: string]: components["schemas"]["ActionOperatingContext"];
            };
            /** Format: int64 */
            nowTs?: null | number | string;
        };
        ActionDegradationDetail: {
            item: components["schemas"]["ActionDegradationItem"];
            recentRecords: components["schemas"]["ActionTimingRecord"][];
            factors: components["schemas"]["ActionFactorSeries"][];
            readOnly: boolean;
        };
        ActionDegradationForecast: {
            /** Format: double */
            slopeMsPerSample: number | string;
            /** Format: double */
            slopeMsPerDay: number | string;
            /** Format: double */
            rSquared: number | string;
            /** Format: int32 */
            cyclesToWarning: null | number | string;
            /** Format: double */
            daysToWarning: null | number | string;
            /** Format: int32 */
            cyclesToTimeout: null | number | string;
            /** Format: double */
            daysToTimeout: null | number | string;
            note: string;
        };
        ActionDegradationItem: {
            actionId: string;
            actionName: string;
            /** Format: int32 */
            deviceId: null | number | string;
            /** Format: int32 */
            sequence: number | string;
            context: components["schemas"]["ActionOperatingContext"];
            baseline: components["schemas"]["ActionBaselineProfile"];
            baselineMatch: components["schemas"]["ActionBaselineMatchLevel"];
            /** Format: int32 */
            completedSampleCount: number | string;
            /** Format: int32 */
            recentSampleCount: number | string;
            /** Format: int32 */
            timeoutCount: number | string;
            /** Format: int32 */
            abortedCount: number | string;
            /** Format: double */
            currentMs: number | string;
            /** Format: double */
            currentEwmaMs: number | string;
            /** Format: double */
            degradationPct: number | string;
            /** Format: double */
            currentP95Ms: number | string;
            /** Format: double */
            currentP99Ms: number | string;
            /** Format: double */
            baselineP95Ms: number | string;
            /** Format: double */
            baselineP99Ms: number | string;
            /** Format: double */
            trendSlopeMsPer100: number | string;
            /** Format: double */
            trendSlopePctPer100: number | string;
            /** Format: double */
            trendRSquared: number | string;
            /** Format: double */
            madOutlierRatio: number | string;
            signals: components["schemas"]["ActionDegradationSignals"];
            changePoints: components["schemas"]["ActionChangePoint"][];
            factorCorrelations: components["schemas"]["ActionFactorCorrelation"][];
            forecast: components["schemas"]["ActionDegradationForecast"];
            /** Format: int32 */
            healthScore: number | string;
            status: components["schemas"]["ActionHealthStatus"];
            scorePenalties: components["schemas"]["ActionHealthPenalty"][];
            recentDurationsMs: (number | string)[];
            ewmaSeriesMs: (number | string)[];
        };
        ActionDegradationReport: {
            /** Format: int64 */
            generatedTs: number | string;
            readOnly: boolean;
            basis: string;
            items: components["schemas"]["ActionDegradationItem"][];
            summary: components["schemas"]["ActionPredictionSummary"];
        };
        ActionDegradationSignals: {
            /** Format: double */
            ewmaLatestMs: number | string;
            /** Format: double */
            ewmaShiftPct: number | string;
            /** Format: double */
            ewmaZScore: number | string;
            /** Format: double */
            ewmaLimitMs: number | string;
            ewmaDrift: boolean;
            /** Format: double */
            cusumUpper: number | string;
            /** Format: double */
            cusumLower: number | string;
            /** Format: double */
            cusumAllowanceMs: number | string;
            /** Format: double */
            cusumDecisionMs: number | string;
            cusumAlarm: boolean;
            /** Format: int32 */
            cusumAlarmIndex: null | number | string;
            /** Format: double */
            robustZScore: number | string;
            /** Format: double */
            madMs: number | string;
            /** Format: double */
            outlierRatio: number | string;
        };
        ActionFactorCorrelation: {
            factorName: string;
            unit: null | string;
            /** Format: int32 */
            sampleCount: number | string;
            /** Format: double */
            pearsonR: number | string;
            /** Format: double */
            spearmanRho: number | string;
            /** Format: double */
            rSquared: number | string;
            /** Format: double */
            tStatistic: number | string;
            significant: boolean;
            direction: string;
            strength: string;
        };
        ActionFactorSample: {
            /** Format: int64 */
            ts: number | string;
            /** Format: double */
            value: number | string;
        };
        ActionFactorSeries: {
            name: string;
            unit: null | string;
            samples: components["schemas"]["ActionFactorSample"][];
            actionId?: null | string;
        };
        ActionHealthPenalty: {
            code: string;
            /** Format: double */
            points: number | string;
            /** Format: double */
            observed: number | string;
        };
        /** @enum {unknown} */
        ActionHealthStatus: "Normal" | "Watch" | "Warning" | "Critical" | "NoData";
        ActionHistogramBucket: {
            /** Format: double */
            fromMs: number | string;
            /** Format: double */
            toMs: number | string;
            /** Format: int32 */
            count: number | string;
        };
        ActionOperatingContext: {
            deviceModel?: null | string;
            recipeId?: null | string;
            loadLevel?: null | string;
            condition?: null | string;
            isEmpty?: boolean;
            key?: null | string;
        };
        /** @enum {unknown} */
        ActionOutcome: "Normal" | "Warning" | "Timeout" | "Aborted";
        ActionPredictionSummary: {
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            normal: number | string;
            /** Format: int32 */
            watch: number | string;
            /** Format: int32 */
            warning: number | string;
            /** Format: int32 */
            critical: number | string;
            /** Format: int32 */
            noData: number | string;
            /** Format: double */
            averageHealthScore: number | string;
            worstActionId: null | string;
            worstActionName: null | string;
        };
        /**
         * @default SampleTs
         * @enum {unknown}
         */
        ActionTimeSource: "SampleTs" | "SourceTs";
        ActionTimingAnalyzeRequest: {
            definitions: components["schemas"]["ActionDefinition"][];
            samples: components["schemas"]["TagValue"][];
            /** Format: int64 */
            nowTs?: null | number | string;
        };
        /**
         * @default Motion
         * @enum {unknown}
         */
        ActionTimingCategory: "Motion" | "Sensor" | "Wait";
        ActionTimingPrecision: {
            timestampSource: string;
            /** Format: double */
            maxMeasurementErrorMs: number | string;
            confidence: string;
            /** @default false */
            interpolated: boolean;
            /** @default 耗时由原始样本时间戳差值计算；不插值、不补齐、不重采样。普通轮询的误差上界为标称轮询间隔，PLC 内部时间戳差值不受轮询周期影响。 */
            note: string;
        };
        ActionTimingRecord: {
            actionId: string;
            actionName: string;
            /** Format: int32 */
            sequence: number | string;
            /** Format: int64 */
            startTs: number | string;
            /** Format: int64 */
            endTs: number | string;
            /** Format: double */
            durationMs: number | string;
            /** Format: double */
            deviationRatio: number | string;
            outcome: components["schemas"]["ActionOutcome"];
            timeSource: string;
            timingConfidence: string;
            /** Format: double */
            maxMeasurementErrorMs: number | string;
            timestampFallback: boolean;
            /** Format: int32 */
            startTagId: number | string;
            /** Format: int32 */
            endTagId: number | string;
            /** Format: double */
            startValue: null | number | string;
            /** Format: double */
            endValue: null | number | string;
            /** Format: int64 */
            gapBeforeMs?: null | number | string;
            detail?: null | string;
            previousActionId?: null | string;
        };
        ActionTimingSnapshot: {
            /** Format: int64 */
            generatedTs: number | string;
            readOnly: boolean;
            definitions: components["schemas"]["ActionDefinition"][];
            stats: components["schemas"]["ActionTimingStats"][];
            anomalies: components["schemas"]["ActionAnomaly"][];
            recentRecords: components["schemas"]["ActionTimingRecord"][];
            /** Format: int64 */
            droppedBusSamples: number | string;
        };
        ActionTimingStats: {
            actionId: string;
            actionName: string;
            category: components["schemas"]["ActionTimingCategory"];
            /** Format: int32 */
            sequence: number | string;
            /** Format: double */
            standardMs: number | string;
            /** Format: double */
            warningMs: number | string;
            /** Format: double */
            timeoutMs: number | string;
            /** Format: int32 */
            windowSize: number | string;
            /** Format: int32 */
            count: number | string;
            /** Format: double */
            meanMs: number | string;
            /** Format: double */
            minMs: number | string;
            /** Format: double */
            maxMs: number | string;
            /** Format: double */
            stdDevMs: number | string;
            /** Format: double */
            p50Ms: number | string;
            /** Format: double */
            p95Ms: number | string;
            /** Format: double */
            p99Ms: number | string;
            /** Format: double */
            meanDeviationRatio: number | string;
            /** Format: double */
            latestMs: number | string;
            /** Format: double */
            latestDeviationRatio: number | string;
            /** Format: int32 */
            warningCount: number | string;
            /** Format: int32 */
            timeoutCount: number | string;
            /** Format: int32 */
            abortedCount: number | string;
            histogram: components["schemas"]["ActionHistogramBucket"][];
            trend: components["schemas"]["ActionTrend"];
            precision: components["schemas"]["ActionTimingPrecision"];
            /** Format: double */
            meanGapBeforeMs?: null | number | string;
            /** Format: double */
            gapTrendMsPer100?: null | number | string;
        };
        ActionTrend: {
            segmentMeansMs: (number | string)[];
            /** Format: double */
            slopeMsPer100: number | string;
            /** Format: double */
            slopePctPer100OfStandard: number | string;
            degrading: boolean;
            note: string;
        };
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
        AiDiagnosisCase: {
            id: string;
            /** Format: int64 */
            createdTs: number | string;
            createdBy: string;
            engineVersion: string;
            kind: string;
            question: string;
            request: components["schemas"]["AiFaultDiagnosisRequest"];
            report: components["schemas"]["AiFaultDiagnosisReport"];
            citationCheck: components["schemas"]["AiDiagnosisCitationCheck"];
            reportSha256: string;
            features?: null | components["schemas"]["AiDiagnosisCaseFeatures"];
        };
        AiDiagnosisCaseCreateRequest: {
            kind: string;
            question?: null | string;
            /** Format: int32 */
            lineId?: null | number | string;
            /** Format: int32 */
            areaId?: null | number | string;
            lineKeyword?: null | string;
            from?: null | string;
            to?: null | string;
            date?: null | string;
            shift?: null | string;
            compareShift?: null | string;
            /** Format: int32 */
            shiftId?: null | number | string;
            /** Format: int32 */
            compareShiftId?: null | number | string;
            compareFrom?: null | string;
            compareTo?: null | string;
            /** Format: int32 */
            deviceId?: null | number | string;
            tagIds?: null | (number | string)[];
            /** Format: int32 */
            top?: null | number | string;
            /** Format: int32 */
            bucketMinutes?: null | number | string;
            deviceModel?: null | string;
        };
        AiDiagnosisCaseFeatures: {
            deviceTypes: string[];
            deviceModels: string[];
            faultCodes: string[];
            actionFeatures: string[];
        };
        AiDiagnosisCaseView: {
            case: components["schemas"]["AiDiagnosisCase"];
            outcome: null | components["schemas"]["AiDiagnosisOutcome"];
            verification?: null | components["schemas"]["AiDiagnosisRepairVerification"];
        };
        AiDiagnosisCheckCandidate: {
            topic: string;
            reason: string;
            basis: string;
            link?: null | string;
            recordType?: null | string;
            recordId?: null | string;
        };
        AiDiagnosisCitationCheck: {
            passed: boolean;
            /** Format: int32 */
            evidenceCount: number | string;
            /** Format: int32 */
            violationCount: number | string;
            violations: components["schemas"]["AiDiagnosisCitationViolation"][];
        };
        AiDiagnosisCitationViolation: {
            code: string;
            detail: string;
            evidenceId?: null | string;
            owner?: null | string;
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
        AiDiagnosisEvaluation: {
            /** Format: int32 */
            totalCases: number | string;
            /** Format: int32 */
            evaluatedCases: number | string;
            /** Format: int32 */
            top1Hits: number | string;
            /** Format: int32 */
            top3Hits: number | string;
            /** Format: double */
            top1Rate: null | number | string;
            /** Format: double */
            top3Rate: null | number | string;
            /** Format: int32 */
            citationViolationCases: number | string;
            /** Format: int32 */
            untraceableCauseCount: number | string;
            /** Format: double */
            traceabilityRate: number | string;
            /** Format: int32 */
            controlActionCount: number | string;
            /** Format: double */
            top1Target: number | string;
            /** Format: double */
            top3Target: number | string;
            /** Format: int32 */
            sampleTarget: number | string;
            meetsTop1Target: boolean;
            meetsTop3Target: boolean;
            meetsSampleTarget: boolean;
            engineVersion: string;
            /** Format: int64 */
            dataAsOf: number | string;
            byKind: {
                [key: string]: components["schemas"]["AiDiagnosisKindMetrics"];
            };
            /** @default evaluation */
            split: string;
            /**
             * Format: int32
             * @default 0
             */
            evaluationLeakCount: number | string;
            byDeviceType?: null | {
                [key: string]: components["schemas"]["AiDiagnosisKindMetrics"];
            };
            byEngineVersion?: null | {
                [key: string]: components["schemas"]["AiDiagnosisKindMetrics"];
            };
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
        AiDiagnosisHistoricalCase: {
            caseId: string;
            kind: string;
            actualRootCauseCode: string;
            actualRootCause: string;
            solution: string;
            /** Format: int32 */
            repairMinutes: number | string;
            /** Format: int32 */
            recurrenceCount: number | string;
            /** Format: int64 */
            recordedTs: number | string;
            /**
             * Format: int32
             * @default 0
             */
            similarityScore: number | string;
            matchedFeatures?: null | string[];
            deviceModel?: null | string;
        };
        AiDiagnosisJobSubmitRequest: {
            kind?: null | string;
            question?: null | string;
            /** Format: int32 */
            lineId?: null | number | string;
            /** Format: int32 */
            areaId?: null | number | string;
            line?: null | string;
            lineKeyword?: null | string;
            from?: null | string;
            to?: null | string;
            date?: null | string;
            shift?: null | string;
            compareShift?: null | string;
            /** Format: int32 */
            shiftId?: null | number | string;
            /** Format: int32 */
            compareShiftId?: null | number | string;
            compareFrom?: null | string;
            compareTo?: null | string;
            /** Format: int32 */
            deviceId?: null | number | string;
            tagIds?: null | components["schemas"]["JsonElement"];
            /** Format: int32 */
            top?: null | number | string;
            /** Format: int32 */
            bucketMinutes?: null | number | string;
            format?: null | string;
        };
        AiDiagnosisJobView: {
            jobId: string;
            id: string;
            status: string;
            state: string;
            kind: null | string;
            question: null | string;
            idempotencyKey: null | string;
            /** Format: int64 */
            createdAt: number | string;
            /** Format: int64 */
            startedAt: null | number | string;
            /** Format: int64 */
            completedAt: null | number | string;
            /** Format: int64 */
            cancelledAt: null | number | string;
            /** Format: int32 */
            attempts: number | string;
            failureReason: null | string;
            error: null | string;
            /** Format: int32 */
            failureStatus: null | number | string;
            traceId: string;
            resultAvailable: boolean;
            resultUrl: string;
        };
        AiDiagnosisKindMetrics: {
            /** Format: int32 */
            cases: number | string;
            /** Format: int32 */
            top1Hits: number | string;
            /** Format: int32 */
            top3Hits: number | string;
            /** Format: double */
            top1Rate: null | number | string;
            /** Format: double */
            top3Rate: null | number | string;
        };
        AiDiagnosisLinks: {
            rawRecords: components["schemas"]["AiDiagnosisRawLink"][];
            report: null | components["schemas"]["AiDiagnosisReportLink"];
            handoverDraft: components["schemas"]["AiDiagnosisDraftLink"];
        };
        AiDiagnosisOutcome: {
            caseId: string;
            actualRootCauseCode: string;
            actualRootCause: string;
            solution: string;
            /** Format: int32 */
            repairMinutes: number | string;
            resolved: boolean;
            split: string;
            /** Format: int32 */
            matchedRank: null | number | string;
            top1Hit: boolean;
            top3Hit: boolean;
            /** Format: int32 */
            recurrenceCount: number | string;
            workOrderNumber: null | string;
            notes: null | string;
            recordedBy: string;
            /** Format: int64 */
            recordedTs: number | string;
            deviceModel?: null | string;
        };
        AiDiagnosisOutcomeRequest: {
            actualRootCauseCode: null | string;
            actualRootCause: null | string;
            solution: null | string;
            /** Format: int32 */
            repairMinutes: null | number | string;
            resolved: boolean;
            confirmed: boolean;
            split?: null | string;
            workOrderNumber?: null | string;
            notes?: null | string;
            deviceModel?: null | string;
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
        AiDiagnosisRepairVerification: {
            caseId: string;
            status: string;
            effective: null | boolean;
            /** Format: int64 */
            scheduledTs: number | string;
            /** Format: int64 */
            windowFrom: number | string;
            /** Format: int64 */
            windowTo: number | string;
            /** Format: int64 */
            verifiedTs: null | number | string;
            postVerdict?: null | string;
            summary?: null | string;
            originalSymptomCodes?: null | string[];
            persistedSymptomCodes?: null | string[];
            engineVersion?: null | string;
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
        AiFaultDiagnosisCause: {
            /** Format: int32 */
            rank: number | string;
            cause: string;
            basis: string;
            confidence: string;
            evidenceIds: string[];
            caveat?: null | string;
            code?: null | string;
        };
        AiFaultDiagnosisCheckStep: {
            /** Format: int32 */
            order: number | string;
            action: string;
            purpose: string;
            evidenceIds: string[];
            target?: null | string;
        };
        AiFaultDiagnosisConfirmation: {
            item: string;
            reason: string;
            evidenceIds: string[];
            uiPath?: null | string;
        };
        AiFaultDiagnosisEvidence: {
            id: string;
            statement: string;
            metric: null | string;
            /** Format: double */
            value: null | number | string;
            unit: null | string;
            recordType: null | string;
            recordId: null | string;
            /** Format: int64 */
            ts: null | number | string;
            uiPath?: null | string;
            apiPath?: null | string;
            metrics?: null | {
                [key: string]: number | string;
            };
            records?: null | components["schemas"]["AiFaultDiagnosisRecordRef"][];
            note?: null | string;
        };
        AiFaultDiagnosisFinding: {
            code: string;
            severity: string;
            title: string;
            detail: string;
            evidenceIds: string[];
        };
        AiFaultDiagnosisRecordRef: {
            recordType: string;
            recordId: string;
            /** Format: int64 */
            ts: null | number | string;
            label?: null | string;
            uiPath?: null | string;
            apiPath?: null | string;
        };
        AiFaultDiagnosisReport: {
            diagnosis: string;
            title: string;
            question: string;
            verdict: string;
            canDetermine: boolean;
            summary: string;
            /** Format: int64 */
            dataAsOf: number | string;
            timeRange: components["schemas"]["AiDiagnosisTimeRange"];
            sectionOrder: string[];
            findings: components["schemas"]["AiFaultDiagnosisFinding"][];
            evidence: components["schemas"]["AiFaultDiagnosisEvidence"][];
            possibleCauses: components["schemas"]["AiFaultDiagnosisCause"][];
            confirmations: components["schemas"]["AiFaultDiagnosisConfirmation"][];
            checkSteps: components["schemas"]["AiFaultDiagnosisCheckStep"][];
            dataSources: components["schemas"]["AiFaultDiagnosisSource"][];
            gaps: components["schemas"]["AiDiagnosisGap"][];
            devices: components["schemas"]["AiDiagnosisDevice"][];
            verifiedSequence: components["schemas"]["AiDiagnosisEvent"][];
            rawRecords: components["schemas"]["AiDiagnosisRawLink"][];
            links: components["schemas"]["AiDiagnosisReportLink"][];
            historicalCases?: null | components["schemas"]["AiDiagnosisHistoricalCase"][];
        };
        AiFaultDiagnosisRequest: {
            kind: string;
            question?: null | string;
            /** Format: int32 */
            lineId?: null | number | string;
            /** Format: int32 */
            areaId?: null | number | string;
            lineKeyword?: null | string;
            from?: null | string;
            to?: null | string;
            date?: null | string;
            shift?: null | string;
            compareShift?: null | string;
            /** Format: int32 */
            shiftId?: null | number | string;
            /** Format: int32 */
            compareShiftId?: null | number | string;
            compareFrom?: null | string;
            compareTo?: null | string;
            /** Format: int32 */
            deviceId?: null | number | string;
            tagIds?: null | (number | string)[];
            /** Format: int32 */
            top?: null | number | string;
            /** Format: int32 */
            bucketMinutes?: null | number | string;
        };
        AiFaultDiagnosisSource: {
            name: string;
            kind: string;
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            /** Format: int32 */
            recordCount: number | string;
            table?: null | string;
            apiPath?: null | string;
            note?: null | string;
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
        AlarmActionResponse: {
            success: boolean;
            alarm: unknown;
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
        AlarmBaseline: {
            /** Format: int32 */
            activeCount: number | string;
            /** Format: int32 */
            activeUnacked: number | string;
            /** Format: int32 */
            activeAcked: number | string;
            active: components["schemas"]["AlarmRef"][];
            truncated: boolean;
        };
        /** @enum {unknown} */
        AlarmCategory: "Process" | "Equipment" | "Safety" | "Diagnostic";
        AlarmChatterStat: {
            source: string;
            /** Format: int32 */
            ruleId: null | number | string;
            /** Format: int32 */
            tagId: null | number | string;
            /** Format: int32 */
            deviceId: null | number | string;
            deviceName: string;
            message: string;
            level: components["schemas"]["AlarmLevel"];
            /** Format: int32 */
            activations: number | string;
            /** Format: int32 */
            episodes: number | string;
            /** Format: int32 */
            maxInWindow: number | string;
            /** Format: int32 */
            chatteringEvents: number | string;
            frequent: boolean;
        };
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
        AlarmEscalateRequest: {
            note?: null | string;
        };
        AlarmFloodAdvice: {
            source: string;
            title: string;
            cause: string;
            action: string;
            reference: string;
            /** Format: int32 */
            ruleId: null | number | string;
            /** Format: int64 */
            knowledgeId: null | number | string;
            /** Format: int64 */
            workOrderId: null | number | string;
            workOrderNumber: string;
        };
        AlarmFloodAnalysisResult: {
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            /** Format: int64 */
            generatedTs: number | string;
            /** Format: int32 */
            windowMinutes: number | string;
            /** Format: int32 */
            floodThreshold: number | string;
            /** Format: int32 */
            chatterCount: number | string;
            /** Format: int32 */
            chatterWindowSec: number | string;
            /** Format: int32 */
            loadedEvents: number | string;
            truncated: boolean;
            /** Format: int32 */
            deviceFilter: null | number | string;
            groupFilter: null | string;
            summary: components["schemas"]["AlarmFloodSummary"];
            groups: components["schemas"]["AlarmFloodGroup"][];
            chatter: components["schemas"]["AlarmChatterStat"][];
        };
        AlarmFloodEvent: {
            /** Format: int64 */
            id: number | string;
            /** Format: int32 */
            ruleId: null | number | string;
            /** Format: int32 */
            tagId: null | number | string;
            /** Format: int32 */
            deviceId: null | number | string;
            deviceName: string;
            /** Format: int32 */
            gatewayId: null | number | string;
            level: components["schemas"]["AlarmLevel"];
            category: components["schemas"]["AlarmCategory"];
            message: string;
            messageEn: null | string;
            /** Format: int64 */
            startTs: number | string;
            /** Format: int64 */
            endTs: null | number | string;
            /** Format: int64 */
            ackTs: null | number | string;
            ackUser: null | string;
            state: string;
            acknowledged: boolean;
            recovered: boolean;
            shelved: boolean;
            suppressed: boolean;
            suppressReason: null | string;
            chattering: boolean;
            firstOut: boolean;
            firstUp: boolean;
            simulated: boolean;
            role: string;
            primaryRootCause: boolean;
            /** Format: int64 */
            derivedFromEventId: null | number | string;
            /** Format: int64 */
            durationMs: number | string;
            /** Format: int64 */
            downtimeMs: number | string;
            /** Format: int64 */
            oeeDowntimeMs: null | number | string;
            advice: components["schemas"]["AlarmFloodAdvice"][];
        };
        AlarmFloodGroup: {
            groupId: string;
            /** Format: int64 */
            startTs: number | string;
            /** Format: int64 */
            endTs: number | string;
            ongoing: boolean;
            /** Format: int64 */
            downtimeMs: number | string;
            /** Format: int32 */
            eventCount: number | string;
            /** Format: int32 */
            rootCauseCandidateCount: number | string;
            /** Format: int32 */
            derivedCount: number | string;
            /** Format: int32 */
            suppressedCount: number | string;
            /** Format: int32 */
            criticalCount: number | string;
            highestLevel: components["schemas"]["AlarmLevel"];
            isFlood: boolean;
            /** Format: int64 */
            firstEventId: number | string;
            /** Format: int64 */
            primaryRootCauseEventId: number | string;
            primaryRootCauseMessage: string;
            /** Format: int32 */
            primaryRootCauseDeviceId: null | number | string;
            primaryRootCauseDeviceName: string;
            primaryRootCauseLevel: components["schemas"]["AlarmLevel"];
            rootCauseBasis: string;
            chainEventIds: (number | string)[];
            links: components["schemas"]["AlarmFloodLink"][];
            events: components["schemas"]["AlarmFloodEvent"][];
        };
        AlarmFloodLink: {
            /** Format: int64 */
            fromEventId: number | string;
            /** Format: int64 */
            toEventId: number | string;
            /** Format: int32 */
            fromDeviceId: null | number | string;
            /** Format: int32 */
            toDeviceId: null | number | string;
            relation: string;
        };
        AlarmFloodSummary: {
            /** Format: int32 */
            totalEvents: number | string;
            /** Format: int32 */
            groupCount: number | string;
            /** Format: int32 */
            correlatedGroupCount: number | string;
            /** Format: int32 */
            floodGroupCount: number | string;
            /** Format: int32 */
            rootCauseCandidateCount: number | string;
            /** Format: int32 */
            derivedCount: number | string;
            /** Format: int32 */
            criticalEvents: number | string;
            /** Format: int32 */
            suppressedEvents: number | string;
            /** Format: int32 */
            chatteringEvents: number | string;
            /** Format: int32 */
            chatteringSources: number | string;
            /** Format: int32 */
            firstOutMarked: number | string;
            /** Format: int32 */
            openEvents: number | string;
            /** Format: int64 */
            groupDowntimeMs: number | string;
            /** Format: int64 */
            eventDowntimeMs: number | string;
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
            status?: null | string;
            /** @default false */
            escalated: boolean;
            /**
             * Format: int32
             * @default 0
             */
            mergedCount: number | string;
            ackUser?: null | string;
            /** Format: int64 */
            ackTs?: null | number | string;
            ackNote?: null | string;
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
            correlationGroup?: null | string;
            /** Format: int64 */
            rootEventId?: null | number | string;
            /**
             * Format: int32
             * @default 0
             */
            mergedCount: number | string;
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
        AlarmRef: {
            /** Format: int32 */
            id: number | string;
            acked: boolean;
            /** Format: int64 */
            startTs: number | string;
        };
        AlarmRelatedReport: {
            /** Format: int64 */
            alarmId: number | string;
            correlationGroup: null | string;
            /** Format: int64 */
            rootEventId: null | number | string;
            related: components["schemas"]["AlarmIncidentEvent"][];
            rootCause: null | components["schemas"]["AlarmRootCauseHint"];
            /** Format: int32 */
            mergedCount: number | string;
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
        AlarmSuppressRequest: {
            reason: null | string;
            /** Format: int32 */
            minutes?: null | number | string;
        };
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
        AlarmUnsuppressRequest: {
            note?: null | string;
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
        ApiCompatibilityMetadata: {
            apiVersion: string;
            supportedVersions: components["schemas"]["ApiVersionView"][];
            errorCodes: components["schemas"]["ApiErrorPolicyView"];
            pagination: components["schemas"]["ApiPaginationPolicyView"];
            idempotency: components["schemas"]["ApiIdempotencyPolicyView"];
            concurrency: components["schemas"]["ApiConcurrencyPolicyView"];
            deprecation: components["schemas"]["ApiDeprecationPolicyView"];
            changelog: string;
            capabilities: string[];
        };
        ApiConcurrencyPolicyView: {
            etagFormat: string;
            requestHeaders: string[];
            bodyRevisionField: string;
            conflictCode: string;
            invalidPreconditionCode: string;
            ifMatchSupported: boolean;
            legacyBodyRevisionSupported: boolean;
        };
        ApiDeprecationPolicyView: {
            headers: string[];
            /** Format: int32 */
            minimumNoticeDays: number | string;
            successorLinkRel: string;
            rule: string;
        };
        ApiErrorPolicyView: {
            catalogVersion: string;
            /** Format: int32 */
            stableCodeCount: number | string;
            documentation: string;
            format: string;
        };
        ApiIdempotencyPolicyView: {
            header: string;
            compatibleAliases: string[];
            /** Format: int32 */
            maxKeyLength: number | string;
            /** Format: int32 */
            replayTtlDays: number | string;
            replayHeaders: string[];
            invalidKeyCode: string;
            conflictCode: string;
            inProgressCode: string;
        };
        ApiPaginationPolicyView: {
            queryParameters: string[];
            envelopeFields: string[];
            responseHeaders: string[];
            standardMode: string;
            invalidCursorCode: string;
            legacyListCompatible: boolean;
        };
        ApiVersionView: {
            version: string;
            status: string;
            /** Format: date */
            introducedOn: string;
            /** Format: date */
            deprecatedOn: null | string;
            /** Format: date */
            sunsetOn: null | string;
            /** Format: date */
            minimumSupportUntil: null | string;
            successor: null | string;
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
            /** Format: int64 */
            revision?: number | string;
            /** Format: int64 */
            version?: number | string;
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
            /** Format: int64 */
            revision?: null | number | string;
            /** Format: int64 */
            expectedRevision?: null | number | string;
            /** Format: int64 */
            version?: null | number | string;
            /** Format: int64 */
            expectedVersion?: null | number | string;
            /** Format: int64 */
            expectedUpdatedTs?: null | number | string;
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
        BackupCompatibilityCheck: {
            status: string;
            canRestore: boolean;
            requiresMigration: boolean;
            legacyPackage: boolean;
            /** Format: int32 */
            formatVersion: number | string;
            backupProductVersion: null | string;
            currentProductVersion: string;
            reasons: string[];
            warnings: string[];
            databases: components["schemas"]["BackupDatabaseCompatibility"][];
        };
        BackupContentCounts: {
            /**
             * Format: int32
             * @default 0
             */
            devices: number | string;
            /**
             * Format: int32
             * @default 0
             */
            tags: number | string;
            /**
             * Format: int32
             * @default 0
             */
            alarmRules: number | string;
            /**
             * Format: int32
             * @default 0
             */
            hmiPages: number | string;
            /**
             * Format: int32
             * @default 0
             */
            hmiResources: number | string;
            /**
             * Format: int32
             * @default 0
             */
            recipes: number | string;
            /**
             * Format: int32
             * @default 0
             */
            recipeTemplates: number | string;
            /**
             * Format: int32
             * @default 0
             */
            scripts: number | string;
            /**
             * Format: int32
             * @default 0
             */
            scriptLibraries: number | string;
            /**
             * Format: int32
             * @default 0
             */
            templates: number | string;
            /**
             * Format: int32
             * @default 0
             */
            drivers: number | string;
            /**
             * Format: int32
             * @default 0
             */
            protocolConfigs: number | string;
            /**
             * Format: int32
             * @default 0
             */
            users: number | string;
            /**
             * Format: int32
             * @default 0
             */
            roles: number | string;
            /**
             * Format: int32
             * @default 0
             */
            roleAssignments: number | string;
            /**
             * Format: int32
             * @default 0
             */
            areas: number | string;
            /**
             * Format: int32
             * @default 0
             */
            certificateReferences: number | string;
        };
        BackupContentDescriptor: {
            key: string;
            title: string;
            path: string;
            /** Format: int32 */
            count: number | string;
            /** @default true */
            canonicalInConfigDb: boolean;
        };
        BackupDatabaseCompatibility: {
            database: string;
            file: string;
            present: boolean;
            hasMigrationHistory: boolean;
            /** Format: int32 */
            appliedCount: number | string;
            /** Format: int32 */
            knownCount: number | string;
            pendingMigrations: string[];
            unknownMigrations: string[];
            status: string;
            detail?: null | string;
        };
        BackupDatabaseVersion: {
            database: string;
            file: string;
            present: boolean;
            hasMigrationHistory: boolean;
            appliedMigrations: string[];
            knownMigrations: string[];
            pendingMigrations: string[];
            unknownMigrations: string[];
            error?: null | string;
        };
        BackupDatabaseVersions: {
            config: null | components["schemas"]["BackupDatabaseVersion"];
            runtime: null | components["schemas"]["BackupDatabaseVersion"];
            history: components["schemas"]["BackupDatabaseVersion"][];
        };
        BackupFile: {
            path: string;
            /** Format: int64 */
            bytes: number | string;
            sha256: string;
        };
        BackupManifest: {
            /** Format: date-time */
            createdAt: string;
            appVersion: string;
            configDb: string;
            /** Format: int32 */
            devices: number | string;
            /** Format: int32 */
            tags: number | string;
            /** Format: int32 */
            alarmRules: number | string;
            /** Format: int32 */
            historyFiles: number | string;
            files: components["schemas"]["BackupFile"][];
            /** @default false */
            encrypted: boolean;
            encryption?: null | string;
            reportsNote?: null | string;
            /**
             * Format: int32
             * @default 0
             */
            formatVersion: number | string;
            productVersion?: null | string;
            systemVersion?: null | components["schemas"]["BackupSystemVersion"];
            databaseVersions?: null | components["schemas"]["BackupDatabaseVersions"];
            counts?: null | components["schemas"]["BackupContentCounts"];
            contents?: null | components["schemas"]["BackupContentDescriptor"][];
            certificateReferences?: null | string[];
        };
        BackupRestoreMapping: {
            source: string;
            target: string;
            mode: string;
        };
        BackupRestorePlan: {
            planVersion: string;
            planId: string;
            /** Format: date-time */
            generatedAt: string;
            /** Format: int32 */
            backupFormatVersion: number | string;
            applicationVersion: null | string;
            productVersion: null | string;
            compatibility: components["schemas"]["BackupCompatibilityCheck"];
            steps: components["schemas"]["BackupRestoreStepDefinition"][];
            mappings: components["schemas"]["BackupRestoreMapping"][];
            expectedCounts: components["schemas"]["BackupContentCounts"];
            healthChecks: string[];
            rollbackStrategy: string;
            remainingDeployment: string[];
        };
        BackupRestorePreview: {
            fileName: string;
            ready: boolean;
            problems: string[];
            plan: null | components["schemas"]["BackupRestorePlan"];
            manifest: null | components["schemas"]["BackupManifest"];
            compatibility: null | components["schemas"]["BackupCompatibilityCheck"];
        };
        BackupRestoreStepDefinition: {
            /** Format: int32 */
            order: number | string;
            key: string;
            title: string;
            description: string;
            /** @default true */
            required: boolean;
        };
        BackupSystemVersion: {
            product: string;
            version: string;
            commit: string;
            buildTime: string;
            assemblyVersion: string;
            configSchema?: null | string;
            runtimeSchema?: null | string;
            historySchema?: null | string;
            buildVersion?: null | string;
        };
        /**
         * @default Hold
         * @enum {unknown}
         */
        BadQualityPolicy: "Hold" | "Skip" | "Zero";
        BatchBaseline: {
            /** Format: int32 */
            totalCount: number | string;
            /** Format: int64 */
            goodTotal: number | string;
            /** Format: int64 */
            scrapTotal: number | string;
            /** Format: int64 */
            reworkTotal: number | string;
            /** Format: int64 */
            pendingInspectionTotal: number | string;
            trackedBatches: components["schemas"]["BatchRef"][];
        };
        BatchRef: {
            /** Format: int32 */
            id: number | string;
            batchNumber: string;
            /** Format: int32 */
            status: number | string;
            /** Format: int32 */
            good: number | string;
            /** Format: int32 */
            scrap: number | string;
            /** Format: int32 */
            rework: number | string;
            /** Format: int32 */
            pendingInspection: number | string;
            reviewResolved: boolean;
        };
        BottleneckAssessment: {
            constraintStationId: null | string;
            constraintStationName: null | string;
            /** Format: double */
            constraintOccupiedMs: null | number | string;
            rawMaxCycleStationId: null | string;
            p95MaxStationId: null | string;
            candidateStationIds: string[];
            basis: string;
            confidence: string;
            explanation: string;
            nextBottleneckAfterImprovementId: null | string;
            nextBottleneckAfterImprovementName: null | string;
            upstreamStarvation: components["schemas"]["WaitAttribution"][];
            downstreamBlocking: components["schemas"]["WaitAttribution"][];
        };
        BuildInfo: {
            product?: string;
            version?: string;
            commit?: string;
            buildTime?: string;
            schema?: components["schemas"]["BuildInfoSchema"];
        };
        BuildInfoSchema: {
            config?: string;
            runtime?: string;
            history?: string;
        };
        BusinessRuleVersionView: {
            /** Format: int64 */
            id: number | string;
            domain: string;
            scope: string;
            /** Format: int32 */
            version: number | string;
            status: string;
            definitionHash: string;
            /** Format: int64 */
            calendarVersion: number | string;
            timeZoneId: string;
            /** Format: int64 */
            effectiveFromTs: number | string;
            /** Format: int64 */
            effectiveToTs: null | number | string;
            /** Format: int64 */
            createdTs: number | string;
            createdBy: string;
            note: string;
            definition: components["schemas"]["JsonElement"];
            /** @default rule-version */
            source: string;
        };
        BusinessScenarioAssertion: {
            kind: string;
            /** Format: int32 */
            ruleId?: null | number | string;
            /** Format: int32 */
            tagId?: null | number | string;
            /** Format: int32 */
            lineId?: null | number | string;
            counter?: null | string;
            /** Format: double */
            expected?: null | number | string;
            state?: null | string;
            quality?: null | string;
        };
        BusinessScenarioAssertionResult: {
            /** Format: int32 */
            order: number | string;
            kind: string;
            target: string;
            passed: boolean;
            expected: string;
            actual: string;
        };
        BusinessScenarioRequest: {
            name: string;
            description?: null | string;
            /** @default true */
            enabled: boolean;
            /** @default true */
            blockPublish: boolean;
            steps?: null | components["schemas"]["BusinessScenarioStep"][];
            assertions?: null | components["schemas"]["BusinessScenarioAssertion"][];
        };
        BusinessScenarioRun: {
            id: string;
            /** Format: int32 */
            scenarioId: number | string;
            scenarioName: string;
            configHash: string;
            scenarioHash: string;
            /** Format: int64 */
            startedTs: number | string;
            /** Format: int64 */
            durationMs: number | string;
            runBy: string;
            passed: boolean;
            /** Format: int32 */
            totalAssertions: number | string;
            /** Format: int32 */
            passedAssertions: number | string;
            /** Format: int32 */
            failedAssertions: number | string;
            summary: string;
            steps: components["schemas"]["BusinessScenarioStepResult"][];
            assertions: components["schemas"]["BusinessScenarioAssertionResult"][];
            /** @default sim-v1 */
            engine: string;
        };
        BusinessScenarioStep: {
            action: string;
            /** Format: int32 */
            tagId?: null | number | string;
            /** Format: int32 */
            deviceId?: null | number | string;
            /** Format: double */
            value?: null | number | string;
            /**
             * Format: int32
             * @default 0
             */
            waitMs: number | string;
            quality?: null | string;
        };
        BusinessScenarioStepResult: {
            /** Format: int32 */
            order: number | string;
            action: string;
            detail: string;
            /** Format: int64 */
            simTs: number | string;
        };
        BusinessScenarioSuiteResult: {
            id: string;
            configHash: string;
            /** Format: int64 */
            runTs: number | string;
            runBy: string;
            /** Format: int32 */
            totalScenarios: number | string;
            /** Format: int32 */
            passedScenarios: number | string;
            /** Format: int32 */
            failedScenarios: number | string;
            allPassed: boolean;
            runs: components["schemas"]["BusinessScenarioRun"][];
        };
        BusinessScenarioView: {
            /** Format: int32 */
            id: number | string;
            name: string;
            description: string;
            enabled: boolean;
            blockPublish: boolean;
            steps: components["schemas"]["BusinessScenarioStep"][];
            assertions: components["schemas"]["BusinessScenarioAssertion"][];
            stepsHash: string;
            /** Format: int64 */
            updatedTs: number | string;
            updatedBy: string;
        };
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
            errorCode?: null | string;
            correlationId?: null | string;
            scriptHash?: string;
            inputDigest?: string;
            outputDigest?: string;
            approvalStatus?: string;
            signatureVerified?: boolean;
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
        CalendarVersionPublishRequest: {
            note?: null | string;
        };
        CapacityScenario: {
            id: string;
            name: string;
            description: string;
            assumptions: string[];
            evidenceStationIds: string[];
            /** Format: double */
            baselineUnitsPerHour: number | string;
            /** Format: double */
            simulatedUnitsPerHour: number | string;
            /** Format: double */
            gainUnitsPerHour: number | string;
            /** Format: double */
            gainPercent: number | string;
            /** Format: double */
            theoreticalUpperBoundPercent: number | string;
            newBottleneckStationId: null | string;
            newBottleneckStationName: null | string;
            bottleneckShifted: boolean;
            estimateKind: string;
            confidence: string;
        };
        CapacitySimulation: {
            /** Format: double */
            observedLineCycleMs: null | number | string;
            /** Format: double */
            effectiveLineCycleMs: null | number | string;
            /** Format: double */
            baselineUnitsPerHour: null | number | string;
            /** Format: double */
            theoreticalMaxUnitsPerHour: null | number | string;
            /** Format: double */
            theoreticalUpperBoundPercent: null | number | string;
            scenarios: components["schemas"]["CapacityScenario"][];
            estimateKind: string;
            estimateVsActualNote: string;
            realizationRisks: string[];
            validationPlan: string[];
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
            /**
             * Format: double
             * @default 0
             */
            actualCycleMs: number | string;
            /**
             * Format: int64
             * @default 0
             */
            timeoutCount: number | string;
            /**
             * Format: int32
             * @default 1
             */
            throttleFactor: number | string;
            state?: null | components["schemas"]["DeviceState"];
            stateReason?: null | string;
            /** Format: int64 */
            stateChangedTs?: null | number | string;
            recoveryAction?: null | string;
            operator?: null | string;
            /**
             * Format: int64
             * @default 0
             */
            queueLength: number | string;
            /**
             * Format: int64
             * @default 0
             */
            lostPoints: number | string;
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
            errorCode?: null | string;
            correlationId?: null | string;
        };
        CommandErrorPayload: {
            code: string;
            message: string;
            traceId: string;
            category: string;
            retryable: boolean;
            details: Record<string, never>;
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
            /** Format: uuid */
            commandId?: null | string;
            idempotencyKey?: null | string;
            /** Format: int64 */
            expireAt?: null | number | string;
            /** Format: int32 */
            expiresInMs?: null | number | string;
            expectedDeviceState?: null | string;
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
            errorCode?: null | string;
            correlationId?: null | string;
            resultCode?: null | string;
            /** Format: int64 */
            executedAt?: null | number | string;
            status?: null | string;
            /** @default false */
            idempotentReplay: boolean;
            category?: null | string;
            retryable?: null | boolean;
            traceId?: null | string;
            details?: null | Record<string, never>;
            error?: null | components["schemas"]["CommandErrorPayload"];
        };
        CommandTraceAlarmActivity: {
            /** Format: int64 */
            id: number | string;
            /** Format: int64 */
            ts: number | string;
            /** Format: int64 */
            alarmEventId: number | string;
            user: null | string;
            action: string;
            note: null | string;
            correlationId: null | string;
        };
        CommandTraceApproval: {
            /** Format: uuid */
            id: string;
            kind: string;
            status: string;
            /** Format: int32 */
            tagId: null | number | string;
            /** Format: int32 */
            sequenceId: null | number | string;
            /** Format: int32 */
            runId: null | number | string;
            requestedBy: string;
            /** Format: int32 */
            requestedByUserId: number | string;
            decidedBy: null | string;
            /** Format: int32 */
            decidedByUserId: null | number | string;
            resultMessage: null | string;
            errorCode: null | string;
            correlationId: null | string;
            /** Format: int64 */
            requestedTs: number | string;
            /** Format: int64 */
            decidedTs: null | number | string;
        };
        CommandTraceAudit: {
            /** Format: int64 */
            id: number | string;
            /** Format: int64 */
            ts: number | string;
            /** Format: int32 */
            userId: null | number | string;
            userName: string;
            action: string;
            result: string;
            commandId: null | string;
            eventPhase: null | string;
            targetType: null | string;
            targetId: null | string;
            correlationId: null | string;
        };
        CommandTraceCommand: {
            /** Format: uuid */
            id: string;
            source: string;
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
            result: null | components["schemas"]["GatewayCommandResult"];
            errorCode: null | string;
            correlationId: null | string;
            /** Format: int64 */
            createdTs: number | string;
            /** Format: int64 */
            completedTs: null | number | string;
            resultCode?: null | string;
            /** Format: int64 */
            executedAt?: null | number | string;
        };
        CommandTraceSequenceRun: {
            /** Format: int32 */
            id: number | string;
            /** Format: int32 */
            sequenceId: number | string;
            sequenceName: string;
            /** Format: int32 */
            areaId: number | string;
            status: string;
            message: null | string;
            errorCode: null | string;
            correlationId: null | string;
            /** Format: int64 */
            startedTs: number | string;
            /** Format: int64 */
            endedTs: null | number | string;
        };
        CommandTraceStatus: {
            correlationId: string;
            commands: components["schemas"]["CommandTraceCommand"][];
            approvals: components["schemas"]["CommandTraceApproval"][];
            sequenceRuns: components["schemas"]["CommandTraceSequenceRun"][];
            audit: components["schemas"]["CommandTraceAudit"][];
            alarmActivities: components["schemas"]["CommandTraceAlarmActivity"][];
            manualCheckRequired: boolean;
            manualCheckMessage: null | string;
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
            errorCode?: null | string;
            correlationId?: null | string;
            resultCode?: null | string;
            /** Format: int64 */
            executedAt?: null | number | string;
        };
        CommissioningAcceptanceLink: {
            phase?: string;
            acceptanceReportId?: string;
            acceptanceStatus?: string;
            acceptanceResultText?: string;
            /** Format: int64 */
            acceptanceCheckedTs?: number | string;
            acceptanceSnapshotHash?: string;
            /** Format: int64 */
            linkedTs?: number | string;
            linkedBy?: string;
            note?: null | string;
            /** Format: int32 */
            openIssuesAtLink?: number | string;
        };
        CommissioningAcceptanceLinkRequest: {
            phase?: null | string;
            acceptanceReportId?: null | string;
            note?: null | string;
        };
        CommissioningAcceptanceView: {
            link?: null | components["schemas"]["CommissioningAcceptanceLink"];
            ready?: boolean;
            /** Format: int32 */
            activeIssues?: number | string;
            /** Format: int32 */
            errorFindings?: number | string;
            /** Format: int32 */
            unverifiedTasks?: number | string;
            readinessText?: string;
        };
        CommissioningActionRecord: {
            key?: string;
            code?: string;
            name?: string;
            kind?: string;
            station?: string;
            /** Format: int32 */
            order?: number | string;
            startSignal?: string;
            doneSignal?: string;
            done2Signal?: string;
            targetSignal?: string;
            actualSignal?: string;
            busySignal?: string;
            faultSignal?: string;
            pressureSignal?: string;
            /** Format: int32 */
            startTagId?: null | number | string;
            /** Format: int32 */
            doneTagId?: null | number | string;
            /** Format: int32 */
            done2TagId?: null | number | string;
            /** Format: int32 */
            targetTagId?: null | number | string;
            /** Format: int32 */
            actualTagId?: null | number | string;
            /** Format: int32 */
            busyTagId?: null | number | string;
            /** Format: int32 */
            faultTagId?: null | number | string;
            /** Format: int32 */
            pressureTagId?: null | number | string;
            /** Format: int64 */
            timeoutMs?: number | string;
            /** Format: int64 */
            taktMs?: number | string;
            /** Format: double */
            tolerance?: null | number | string;
            /** Format: double */
            targetValue?: null | number | string;
            /** Format: double */
            pressureMin?: null | number | string;
            /** Format: double */
            pressureMax?: null | number | string;
            /** Format: double */
            stabilityBand?: null | number | string;
            /** Format: int64 */
            establishMs?: number | string;
            unresolvedSignals?: string[];
            missingParams?: string[];
        };
        CommissioningBottleneckView: {
            station?: null | string;
            /** Format: int64 */
            cycleMs?: null | number | string;
            /** Format: int64 */
            taktTargetMs?: null | number | string;
            /** Format: double */
            loadRatio?: null | number | string;
            stations?: components["schemas"]["CommissioningTaktStationView"][];
        };
        CommissioningCategoryView: {
            key?: string;
            name?: string;
            description?: string;
            counts?: components["schemas"]["CommissioningTaskCounts"];
            tasks?: components["schemas"]["CommissioningTaskRecord"][];
        };
        CommissioningEdgeRecord: {
            /** Format: int64 */
            ts?: number | string;
            on?: boolean;
        };
        CommissioningFindingRecord: {
            code?: string;
            severity?: string;
            message?: string;
            params?: {
                [key: string]: string;
            };
            /** Format: int64 */
            firstTs?: number | string;
            /** Format: int64 */
            lastTs?: number | string;
            /** Format: int32 */
            seenCount?: number | string;
        };
        CommissioningImportBatch: {
            id?: string;
            kind?: string;
            fileName?: string;
            importedBy?: string;
            /** Format: int64 */
            importedTs?: number | string;
            /** Format: int32 */
            rowCount?: number | string;
            /** Format: int32 */
            acceptedCount?: number | string;
            /** Format: int32 */
            rejectedCount?: number | string;
            sha256?: string;
            errors?: components["schemas"]["CommissioningImportRowError"][];
        };
        CommissioningImportRequest: {
            kind?: null | string;
            fileName?: null | string;
            text?: null | string;
            contentBase64?: null | string;
        };
        CommissioningImportResult: {
            batch?: components["schemas"]["CommissioningImportBatch"];
            /** Format: int32 */
            tasksGenerated?: number | string;
            /** Format: int32 */
            pointsTotal?: number | string;
            /** Format: int32 */
            pointsMapped?: number | string;
            /** Format: int32 */
            pointsUnmapped?: number | string;
            /** Format: int32 */
            actionsTotal?: number | string;
            /** Format: int32 */
            actionsBlocked?: number | string;
            /** Format: int32 */
            stationsTotal?: number | string;
            /** Format: int32 */
            issuesOpen?: number | string;
            /** Format: int32 */
            issuesTotal?: number | string;
        };
        CommissioningImportRowError: {
            /** Format: int32 */
            row?: number | string;
            field?: string;
            message?: string;
        };
        CommissioningIssueNoteRequest: {
            note?: null | string;
        };
        CommissioningIssueRecord: {
            id?: string;
            taskKey?: string;
            category?: string;
            code?: string;
            severity?: string;
            title?: string;
            description?: string;
            targetType?: string;
            targetId?: string;
            targetName?: string;
            status?: string;
            /** Format: int64 */
            foundTs?: number | string;
            /** Format: int64 */
            lastSeenTs?: number | string;
            /** Format: int64 */
            rectifiedTs?: null | number | string;
            rectifiedBy?: null | string;
            rectificationNote?: null | string;
            /** Format: int64 */
            verifiedTs?: null | number | string;
            verifiedBy?: null | string;
            verificationNote?: null | string;
            /** Format: int64 */
            closedTs?: null | number | string;
            closedBy?: null | string;
            /** Format: int64 */
            reopenedTs?: null | number | string;
            /** Format: int32 */
            recheckAttempts?: number | string;
            /** Format: int64 */
            updatedTs?: number | string;
            verifications?: components["schemas"]["CommissioningVerificationRecord"][];
        };
        CommissioningIssueSummary: {
            /** Format: int32 */
            total?: number | string;
            /** Format: int32 */
            open?: number | string;
            /** Format: int32 */
            rectified?: number | string;
            /** Format: int32 */
            verified?: number | string;
            /** Format: int32 */
            reopened?: number | string;
            /** Format: int32 */
            closed?: number | string;
            /** Format: int32 */
            errors?: number | string;
            /** Format: int32 */
            warnings?: number | string;
            /** Format: int32 */
            active?: number | string;
        };
        CommissioningIssueVerifyRequest: {
            note?: null | string;
            resetObservation?: null | boolean;
        };
        CommissioningManualRecord: {
            result?: string;
            note?: string;
            by?: string;
            /** Format: int64 */
            ts?: number | string;
        };
        CommissioningParsedImport: {
            kind?: string;
            points?: null | components["schemas"]["CommissioningPointRecord"][];
            actions?: null | components["schemas"]["CommissioningActionRecord"][];
            stations?: null | components["schemas"]["CommissioningStationRecord"][];
            errors?: null | components["schemas"]["CommissioningImportRowError"][];
            /** Format: int32 */
            rowCount?: number | string;
            /** Format: int32 */
            acceptedCount?: number | string;
            /** Format: int32 */
            rejectedCount?: number | string;
        };
        CommissioningPointMappingRequest: {
            pointKey?: null | string;
            /** Format: int32 */
            tagId?: null | number | string;
        };
        CommissioningPointRecord: {
            key?: string;
            code?: string;
            name?: string;
            source?: string;
            device?: string;
            station?: string;
            address?: string;
            direction?: string;
            signalType?: string;
            unit?: string;
            expected?: null | string;
            description?: null | string;
            /** Format: int32 */
            tagId?: null | number | string;
            tagName?: string;
            mappingStatus?: string;
            mappingMessage?: null | string;
            hasBaseline?: boolean;
            /** Format: int32 */
            totalSamples?: number | string;
            /** Format: int32 */
            validChangeCount?: number | string;
            /** Format: int32 */
            risingCount?: number | string;
            /** Format: int32 */
            fallingCount?: number | string;
            /** Format: int32 */
            badQualitySamples?: number | string;
            /** Format: int32 */
            simulatedSamples?: number | string;
            /** Format: int32 */
            abnormalSamples?: number | string;
            /** Format: int32 */
            outOfOrderSamples?: number | string;
            /** Format: double */
            lastValue?: null | number | string;
            lastText?: null | string;
            lastQuality?: null | string;
            /** Format: int64 */
            lastValueTs?: null | number | string;
            /** Format: int64 */
            firstSampleTs?: null | number | string;
            /** Format: int64 */
            lastSampleTs?: null | number | string;
            /** Format: int64 */
            firstChangeTs?: null | number | string;
            /** Format: int64 */
            lastChangeTs?: null | number | string;
            recentEdges?: components["schemas"]["CommissioningEdgeRecord"][];
            verification?: string;
        };
        CommissioningPointSummary: {
            /** Format: int32 */
            total?: number | string;
            /** Format: int32 */
            mapped?: number | string;
            /** Format: int32 */
            unmapped?: number | string;
            /** Format: int32 */
            verified?: number | string;
            /** Format: int32 */
            unverified?: number | string;
            /** Format: int32 */
            manuallyConfirmed?: number | string;
            /** Format: int64 */
            validChanges?: number | string;
            /** Format: int64 */
            totalSamples?: number | string;
            /** Format: int64 */
            badQualitySamples?: number | string;
            /** Format: int64 */
            simulatedSamples?: number | string;
            /** Format: int64 */
            abnormalSamples?: number | string;
        };
        CommissioningReport: {
            id?: string;
            sessionId?: string;
            sessionName?: string;
            note?: null | string;
            projectName?: string;
            /** Format: int64 */
            generatedTs?: number | string;
            generatedBy?: string;
            productVersion?: string;
            configVersion?: string;
            sessionStatus?: string;
            /** Format: int64 */
            monitoringStartedTs?: null | number | string;
            /** Format: int64 */
            monitoringStoppedTs?: null | number | string;
            /** Format: int64 */
            lastSampleTs?: null | number | string;
            readOnlyCollection?: boolean;
            result?: string;
            resultText?: string;
            taskCounts?: components["schemas"]["CommissioningTaskCounts"];
            points?: components["schemas"]["CommissioningPointSummary"];
            issueSummary?: components["schemas"]["CommissioningIssueSummary"];
            categories?: components["schemas"]["CommissioningCategoryView"][];
            pointChecklist?: components["schemas"]["CommissioningPointRecord"][];
            issues?: components["schemas"]["CommissioningIssueRecord"][];
            bottleneck?: null | components["schemas"]["CommissioningBottleneckView"];
            acceptance?: null | components["schemas"]["CommissioningAcceptanceLink"];
            imports?: components["schemas"]["CommissioningImportBatch"][];
            stations?: components["schemas"]["CommissioningStationRecord"][];
            contentHash?: string;
        };
        CommissioningReportSummary: {
            id?: string;
            sessionId?: string;
            sessionName?: string;
            /** Format: int64 */
            generatedTs?: number | string;
            generatedBy?: string;
            result?: string;
            resultText?: string;
            /** Format: int32 */
            totalTasks?: number | string;
            /** Format: int32 */
            passed?: number | string;
            /** Format: int32 */
            failed?: number | string;
            /** Format: int32 */
            warning?: number | string;
            /** Format: int32 */
            unverified?: number | string;
            /** Format: int32 */
            pointsTotal?: number | string;
            /** Format: int32 */
            pointsVerified?: number | string;
            /** Format: int32 */
            pointsUnverified?: number | string;
            /** Format: int32 */
            issuesActive?: number | string;
            /** Format: int32 */
            issuesVerified?: number | string;
            contentHash?: string;
            acceptance?: null | components["schemas"]["CommissioningAcceptanceLink"];
        };
        CommissioningSessionCreateRequest: {
            name?: null | string;
            note?: null | string;
            thresholds?: null | components["schemas"]["CommissioningThresholds"];
        };
        CommissioningSessionDetail: {
            summary?: components["schemas"]["CommissioningSessionSummary"];
            imports?: components["schemas"]["CommissioningImportBatch"][];
            stations?: components["schemas"]["CommissioningStationRecord"][];
            actions?: components["schemas"]["CommissioningActionRecord"][];
            points?: components["schemas"]["CommissioningPointRecord"][];
            tasks?: components["schemas"]["CommissioningTaskRecord"][];
            issues?: components["schemas"]["CommissioningIssueRecord"][];
            bottleneck?: components["schemas"]["CommissioningBottleneckView"];
            acceptance?: components["schemas"]["CommissioningAcceptanceView"];
        };
        CommissioningSessionSummary: {
            id?: string;
            name?: string;
            note?: null | string;
            status?: string;
            createdBy?: string;
            /** Format: int64 */
            createdTs?: number | string;
            /** Format: int64 */
            updatedTs?: number | string;
            updatedBy?: string;
            /** Format: int64 */
            monitoringStartedTs?: null | number | string;
            /** Format: int64 */
            monitoringStoppedTs?: null | number | string;
            /** Format: int64 */
            lastEvaluatedTs?: null | number | string;
            /** Format: int32 */
            pointsTotal?: number | string;
            /** Format: int32 */
            pointsVerified?: number | string;
            /** Format: int32 */
            pointsUnverified?: number | string;
            /** Format: int32 */
            pointsManuallyConfirmed?: number | string;
            /** Format: int32 */
            pointsUnmapped?: number | string;
            /** Format: int32 */
            tasksTotal?: number | string;
            /** Format: int32 */
            tasksPassed?: number | string;
            /** Format: int32 */
            tasksFailed?: number | string;
            /** Format: int32 */
            tasksWarning?: number | string;
            /** Format: int32 */
            tasksUnverified?: number | string;
            /** Format: int32 */
            tasksPending?: number | string;
            /** Format: int32 */
            tasksBlocked?: number | string;
            /** Format: int32 */
            tasksWaived?: number | string;
            /** Format: int32 */
            issuesTotal?: number | string;
            /** Format: int32 */
            issuesOpen?: number | string;
            /** Format: int32 */
            issuesRectified?: number | string;
            /** Format: int32 */
            issuesVerified?: number | string;
            /** Format: int32 */
            issuesReopened?: number | string;
            /** Format: int32 */
            issuesClosed?: number | string;
            tasksByCategory?: {
                [key: string]: number | string;
            };
            acceptance?: null | components["schemas"]["CommissioningAcceptanceLink"];
            lastReportId?: null | string;
            configVersion?: string;
            readOnlyCollection?: boolean;
            thresholds?: components["schemas"]["CommissioningThresholds"];
        };
        CommissioningStationRecord: {
            name?: string;
            /** Format: int64 */
            taktTargetMs?: number | string;
            /** Format: int64 */
            maxWaitMs?: null | number | string;
            source?: string;
            note?: null | string;
        };
        CommissioningTaktStationView: {
            station?: string;
            /** Format: int64 */
            taktTargetMs?: null | number | string;
            /** Format: int32 */
            completedCycles?: number | string;
            /** Format: int64 */
            lastCycleMs?: null | number | string;
            /** Format: int64 */
            maxCycleMs?: null | number | string;
            /** Format: double */
            avgCycleMs?: null | number | string;
            /** Format: int64 */
            maxWaitMs?: null | number | string;
            /** Format: double */
            loadRatio?: null | number | string;
            bottleneck?: boolean;
        };
        CommissioningTaskConfirmRequest: {
            taskKey?: null | string;
            result?: null | string;
            note?: null | string;
        };
        CommissioningTaskCounts: {
            /** Format: int32 */
            total?: number | string;
            /** Format: int32 */
            passed?: number | string;
            /** Format: int32 */
            failed?: number | string;
            /** Format: int32 */
            warning?: number | string;
            /** Format: int32 */
            unverified?: number | string;
            /** Format: int32 */
            pending?: number | string;
            /** Format: int32 */
            blocked?: number | string;
            /** Format: int32 */
            waived?: number | string;
            /** Format: int32 */
            manuallyConfirmed?: number | string;
            errorFindings?: components["schemas"]["CommissioningFindingRecord"][];
            warningFindings?: components["schemas"]["CommissioningFindingRecord"][];
        };
        CommissioningTaskRecord: {
            key?: string;
            category?: string;
            title?: string;
            targetType?: string;
            targetId?: string;
            targetName?: string;
            requirement?: string;
            autoStatus?: string;
            status?: string;
            autoSummary?: string;
            metrics?: {
                [key: string]: number | string;
            };
            details?: {
                [key: string]: string;
            };
            findings?: components["schemas"]["CommissioningFindingRecord"][];
            manual?: null | components["schemas"]["CommissioningManualRecord"];
            /** Format: int64 */
            evidenceSinceTs?: null | number | string;
            /** Format: int64 */
            lastEvaluatedTs?: null | number | string;
            linkPath?: null | string;
            readOnly?: boolean;
        };
        CommissioningTemplateColumn: {
            kind?: string;
            name?: string;
            description?: string;
            header?: string;
            sampleRow?: string;
            fields?: components["schemas"]["CommissioningTemplateField"][];
        };
        CommissioningTemplateField: {
            name?: string;
            label?: string;
            required?: boolean;
            example?: string;
        };
        CommissioningTemplatesView: {
            templates?: components["schemas"]["CommissioningTemplateColumn"][];
        };
        CommissioningThresholds: {
            /** Format: int32 */
            minValidChanges?: number | string;
            /** Format: int64 */
            stuckAfterMs?: number | string;
            /** Format: int64 */
            noDataAfterMs?: number | string;
            /** Format: double */
            badQualityRatio?: number | string;
            /** Format: int32 */
            badQualityMinSamples?: number | string;
            /** Format: int64 */
            alarmTimeoutMs?: number | string;
            /** Format: int64 */
            defaultActionTimeoutMs?: number | string;
            /** Format: int64 */
            defaultWaitMs?: number | string;
        };
        CommissioningVerificationRecord: {
            /** Format: int32 */
            attemptNo?: number | string;
            /** Format: int64 */
            ts?: number | string;
            by?: string;
            result?: string;
            note?: string;
            taskStatus?: string;
            resetObservation?: boolean;
            /** Format: int32 */
            remainingFindings?: number | string;
        };
        ConfigBaseline: {
            /** Format: int32 */
            versionCount: number | string;
            /** Format: int32 */
            latestVersionId: null | number | string;
            latestVersionSha: null | string;
            /** Format: int64 */
            latestVersionTs: null | number | string;
            configSha: null | string;
            /** Format: int64 */
            lastSyncTs: number | string;
        };
        /**
         * @default Skip
         * @enum {unknown}
         */
        ConflictResolution: "Overwrite" | "Skip" | "Rename";
        ConsistencyRepairRequest: {
            kind: string;
        };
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
        ControlBaseline: {
            /** Format: int32 */
            unfinishedCount: number | string;
            unfinished: components["schemas"]["ControlCommandRef"][];
            /** Format: int32 */
            unknownCount: number | string;
            unknown: components["schemas"]["ControlCommandRef"][];
            /** Format: int32 */
            runningSequences: number | string;
            runningSequenceRuns: components["schemas"]["ControlSequenceRef"][];
            /** Format: int32 */
            interruptedSequences: number | string;
            interruptedSequenceRuns: components["schemas"]["ControlSequenceRef"][];
            /** Format: int32 */
            unreleasedMomentary: number | string;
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
        ControlCommandRef: {
            /** Format: uuid */
            id: string;
            state: string;
            /** Format: int32 */
            deviceId: number | string;
            /** Format: int32 */
            tagId: number | string;
        };
        /** @enum {unknown} */
        ControlLockoutKind: "NoOperate" | "Maintenance" | "EmergencyStop";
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
        ControlSequenceRef: {
            /** Format: int32 */
            id: number | string;
            name: string;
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
        CorrectionDecisionRequest: {
            note: null | string;
        };
        CostControlSnapshot: {
            /** Format: int64 */
            ts: number | string;
            /** Format: int32 */
            siteLimit: number | string;
            /** Format: int32 */
            siteActive: number | string;
            /** Format: int32 */
            siteNormalLimit: number | string;
            /** Format: int32 */
            reservedForHigh: number | string;
            /** Format: int32 */
            userMaxConcurrent: number | string;
            lanes: components["schemas"]["CostLaneSnapshot"][];
            users: components["schemas"]["CostUserActiveSnapshot"][];
            quotaDate: string;
            quota: components["schemas"]["CostQuotaUserSnapshot"][];
            recentRejections: components["schemas"]["CostRejectionSnapshot"][];
            /** Format: int64 */
            admitted: number | string;
            /** Format: int64 */
            rejected: number | string;
            /** Format: int64 */
            timedOut: number | string;
            /** Format: int64 */
            completed: number | string;
        };
        CostLaneSnapshot: {
            lane: string;
            /** Format: int32 */
            limit: number | string;
            /** Format: int32 */
            active: number | string;
            /** Format: int64 */
            admitted: number | string;
            /** Format: int64 */
            rejected: number | string;
            /** Format: int64 */
            timedOut: number | string;
            /** Format: int64 */
            completed: number | string;
        };
        CostQuotaUserSnapshot: {
            userKey: string;
            /** Format: int32 */
            tasks: number | string;
            /** Format: int32 */
            aiCalls: number | string;
        };
        CostRejectionSnapshot: {
            /** Format: int64 */
            ts: number | string;
            lane: string;
            userKey: string;
            code: string;
            scope: string;
            /** Format: int32 */
            limit: number | string;
            /** Format: int32 */
            active: number | string;
            message: string;
        };
        CostUserActiveSnapshot: {
            userKey: string;
            /** Format: int32 */
            active: number | string;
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
            reasonCode?: null | string;
            /** @default false */
            requireApproval: boolean;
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
            /** @default Other */
            reasonCode: string;
            /** @default Approved */
            status: string;
            /** @default false */
            requiresApproval: boolean;
            approvedBy?: null | string;
            /** Format: int64 */
            approvedTs?: null | number | string;
            approvalNote?: null | string;
            /** Format: int64 */
            ruleVersionId?: null | number | string;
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
        CreateWebhookRequest: {
            url: string;
            /** Format: int32 */
            areaId?: null | number | string;
            minLevel?: components["schemas"]["AlarmLevel"];
            /** @default true */
            onRecover: boolean;
            secret?: null | string;
            name?: null | string;
            /** Format: int32 */
            timeoutMs?: null | number | string;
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
            /**
             * Format: int32
             * @default 0
             */
            cpuTimeMs: number | string;
            /**
             * Format: int32
             * @default 0
             */
            maxOutputBytes: number | string;
            /**
             * Format: int32
             * @default 0
             */
            memoryLimitMb: number | string;
            /**
             * Format: int32
             * @default 0
             */
            maxChildProcesses: number | string;
            /** @default false */
            allowNetwork: boolean;
            allowedDirectories?: null | string[];
            /** @default false */
            requireScriptSignature: boolean;
            /** @default process */
            isolationMode: string;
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
        DeliveryChecklistCountsView: {
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            passed: number | string;
            /** Format: int32 */
            failed: number | string;
            /** Format: int32 */
            notExecuted: number | string;
            /** Format: int32 */
            notApplicable: number | string;
            /** Format: int32 */
            evidence: number | string;
            /** Format: int32 */
            signoffs: number | string;
        };
        DeliveryChecklistCreateRequest: {
            phase: null | string;
            environment?: null | string;
            title?: null | string;
            note?: null | string;
            acceptanceReportId?: null | string;
        };
        DeliveryChecklistDefinitionView: {
            key: string;
            /** Format: int32 */
            sequence: number | string;
            category: string;
            title: string;
            method: string;
            expected: string;
            nature: string;
            binding: string;
            required: boolean;
            evidenceHint: string;
            commandHint: null | string;
        };
        DeliveryChecklistItemView: {
            /** Format: int32 */
            id: number | string;
            key: string;
            /** Format: int32 */
            sequence: number | string;
            category: string;
            title: string;
            method: string;
            expected: string;
            nature: string;
            binding: string;
            required: boolean;
            evidenceHint: string;
            commandHint: null | string;
            status: string;
            actual: string;
            note: string;
            operator: null | string;
            /** Format: int64 */
            executedTs: null | number | string;
            /** Format: int32 */
            evidenceCount: number | string;
            evidence: components["schemas"]["AcceptanceEvidenceView"][];
        };
        DeliveryChecklistRecordRequest: {
            status: null | string;
            actual: null | string;
            note: null | string;
        };
        DeliveryChecklistRunSummary: {
            id: string;
            phase: string;
            status: string;
            locked: boolean;
            title: string;
            productVersion: string;
            configVersion: string;
            createdBy: string;
            /** Format: int64 */
            createdTs: number | string;
            /** Format: int64 */
            signedTs: null | number | string;
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            passed: number | string;
            /** Format: int32 */
            failed: number | string;
            /** Format: int32 */
            notExecuted: number | string;
            /**
             * Format: int32
             * @default 0
             */
            openFindings: number | string;
        };
        DeliveryChecklistRunView: {
            id: string;
            templateVersion: string;
            phase: string;
            environment: string;
            status: string;
            locked: boolean;
            title: string;
            note: string;
            productVersion: string;
            configVersion: string;
            configContentHash: string;
            planSha256: string;
            acceptanceReportId: null | string;
            createdBy: string;
            /** Format: int64 */
            createdTs: number | string;
            updatedBy: string;
            /** Format: int64 */
            updatedTs: number | string;
            /** Format: int64 */
            signedTs: null | number | string;
            signatureHash: null | string;
            /** Format: int64 */
            lockedTs: null | number | string;
            scanFileName: null | string;
            hasScan: boolean;
            readiness: components["schemas"]["AcceptanceRunReadinessView"];
            counts: components["schemas"]["DeliveryChecklistCountsView"];
            items: components["schemas"]["DeliveryChecklistItemView"][];
            signoffs: components["schemas"]["AcceptanceSignoffView"][];
            plainText: string;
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
        DeviceDependencyRequest: {
            /** Format: int32 */
            upstreamDeviceId: number | string;
            /** Format: int32 */
            downstreamDeviceId: number | string;
            relation: null | string;
            note: null | string;
            /** @default true */
            enabled: boolean;
        };
        DeviceDependencyView: {
            /** Format: int32 */
            id: number | string;
            /** Format: int32 */
            upstreamDeviceId: number | string;
            upstreamDeviceName: string;
            /** Format: int32 */
            downstreamDeviceId: number | string;
            downstreamDeviceName: string;
            relation: string;
            note: string;
            enabled: boolean;
            /** Format: int64 */
            updatedTs: number | string;
            updatedBy: string;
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
        /** @enum {unknown} */
        DeviceState: "Created" | "Connecting" | "Connected" | "Degraded" | "Disconnected" | "Recovering" | "Disabled" | "Faulted" | null;
        DeviceStateChange: {
            /** Format: int32 */
            deviceId: number | string;
            deviceName: string;
            source: string;
            trigger: string;
            reason: string;
            previousState: components["schemas"]["DeviceState"];
            currentState: components["schemas"]["DeviceState"];
            /** Format: int64 */
            occurredTs: number | string;
            error?: null | string;
            recoveryAction?: null | string;
            /** @default system */
            operator: string;
            /**
             * Format: int64
             * @default 0
             */
            id: number | string;
            correlationId?: null | string;
        };
        /** @enum {unknown} */
        DeviceStateEvent: "StartConnect" | "ConnectSucceeded" | "ConnectFailed" | "PollSucceeded" | "PollDegraded" | "PollFailed" | "BeginRecovery" | "Disable" | "Fault" | "Recover";
        DeviceStateHistoryPage: {
            /** Format: int32 */
            deviceId: number | string;
            currentState: null | components["schemas"]["DeviceState"];
            stateReason: null | string;
            /** Format: int64 */
            stateChangedTs: null | number | string;
            recoveryAction: null | string;
            operator: null | string;
            error: null | string;
            items: components["schemas"]["DeviceStateChange"][];
        };
        DeviceStateMachineInfo: {
            states: components["schemas"]["DeviceStateOption"][];
            transitions: components["schemas"]["DeviceTransitionRow"][];
            events: string[];
            rejects: components["schemas"]["StateMachineRejectReason"][];
        };
        DeviceStateOption: {
            state: string;
            label: string;
        };
        DeviceTransitionRow: {
            event: components["schemas"]["DeviceStateEvent"];
            from: string;
            to: components["schemas"]["DeviceState"];
            effect: string;
            /** @default true */
            allowed: boolean;
            rejectCode?: null | string;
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
        DriverCapabilitiesDto: {
            supportsBatchRead: boolean;
            supportsBatchWrite: boolean;
            supportsSubscription: boolean;
            supportsTimestamp: boolean;
            supportsQualityCode: boolean;
            supportsReconnect: boolean;
            supportsSimulation: boolean;
            supportsDiagnostics: boolean;
            /** Format: int32 */
            maxAddressRange: number | string;
            /** Format: int32 */
            maxBatchPoints: number | string;
            /** Format: int32 */
            recommendedScanPeriodMs: number | string;
            /** Format: int32 */
            maxReadRegisters: number | string;
            /** Format: int32 */
            maxReadBits: number | string;
            /** Format: int32 */
            maxReadBytes: number | string;
            /** Format: int32 */
            maxReadBlocks: number | string;
            /** Format: int32 */
            maxReadTags: number | string;
            supportsText: boolean;
            supportsImmediateRead: boolean;
            /** Format: int32 */
            readBackDelayMs: number | string;
            supportedPlatforms: string[];
            /** Format: int32 */
            connectTimeoutMs: number | string;
            /** Format: int32 */
            readTimeoutMs: number | string;
            /** Format: int32 */
            writeTimeoutMs: number | string;
            /** Format: int32 */
            maxConcurrency: number | string;
            /** Format: int32 */
            maxBatchSize: number | string;
            supportedDataTypes: components["schemas"]["TagDataType"][];
            supportedByteOrders: components["schemas"]["ByteOrder"][];
            reconnect: components["schemas"]["DriverReconnectPolicyDto"];
        };
        DriverReconnectPolicyDto: {
            enabled: boolean;
            /** Format: int32 */
            maxAttempts: number | string;
            /** Format: int32 */
            initialDelayMs: number | string;
            /** Format: int32 */
            maxDelayMs: number | string;
            /** Format: double */
            backoffFactor: number | string;
            /** Format: int32 */
            stableResetMs: number | string;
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
        ExternalApiKeyRotated: {
            key: components["schemas"]["ExternalApiKeyView"];
            secret: string;
            /** Format: int64 */
            previousSecretValidUntilTs: null | number | string;
        };
        ExternalApiKeyView: {
            /** Format: int32 */
            id: number | string;
            name: string;
            keyPrefix: string;
            scopes: string[];
            areaIds: null | (number | string)[];
            /** Format: int32 */
            rateLimitPerMinute: number | string;
            enabled: boolean;
            /** Format: int64 */
            createdTs: number | string;
            createdBy: null | string;
            /** Format: int64 */
            lastUsedTs: null | number | string;
            /** Format: int64 */
            revokedTs: null | number | string;
            notes: null | string;
            /** @default false */
            areaRestrictionInvalid: boolean;
            /**
             * Format: int32
             * @default 1
             */
            keyVersion: number | string;
            /** Format: int64 */
            previousKeyExpiresTs?: null | number | string;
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
            /** Format: uuid */
            commandId?: null | string;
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
            errorCode?: null | string;
            correlationId?: null | string;
            category?: null | string;
            retryable?: null | boolean;
            traceId?: null | string;
            details?: null | Record<string, never>;
            error?: null | components["schemas"]["CommandErrorPayload"];
        };
        ExternalCursorPageOfExternalTagView: {
            items: components["schemas"]["ExternalTagView"][];
            nextCursor: null | string;
            hasMore: boolean;
        };
        ExternalCursorPageOfObject: {
            items: unknown[];
            nextCursor: null | string;
            hasMore: boolean;
        };
        ExternalDeprecationPolicy: {
            headers: string[];
            /** Format: int32 */
            minimumNoticeDays: number | string;
            successorLinkRel: string;
            rule: string;
        };
        ExternalExportRequest: {
            tagIds: null | (number | string)[];
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            resolution?: null | string;
            /** Format: int32 */
            maxPoints?: null | number | string;
        };
        ExternalExportView: {
            exportId: string;
            status: string;
            /** Format: int32 */
            progress: number | string;
            tagIds: (number | string)[];
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            resolution: null | string;
            /** Format: int64 */
            createdAt: number | string;
            /** Format: int64 */
            startedAt: null | number | string;
            /** Format: int64 */
            completedAt: null | number | string;
            /** Format: int64 */
            estimatedSourceRows: number | string;
            failureReason: null | string;
            errorCode: null | string;
            /** Format: int64 */
            resultBytes: number | string;
            /** Format: int32 */
            resultRows: number | string;
            traceId: string;
            resultAvailable: boolean;
            statusUrl: string;
            resultUrl: string;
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
        ExternalMetaHeaders: {
            version: string;
            scadaVersion: string;
            trace: string;
            correlation: string;
            rateLimit: string[];
            retryAfter: string;
            cursorMore: string;
            cursorNext: string;
            idempotency: string;
        };
        ExternalMetaLimits: {
            /** Format: int32 */
            maxRequestBytes: number | string;
            /** Format: int32 */
            maxResponseBytes: number | string;
            /** Format: int32 */
            maxTagPageSize: number | string;
            /** Format: int32 */
            maxAlarmPageSize: number | string;
            /** Format: int32 */
            maxExportTags: number | string;
            /** Format: int32 */
            maxExportRangeDays: number | string;
        };
        ExternalMetaRateLimit: {
            /** Format: int32 */
            limit: number | string;
            /** Format: int32 */
            windowSeconds: number | string;
        };
        ExternalMetaSdk: {
            language: string;
            module: string;
            version: string;
        };
        ExternalMetaView: {
            apiVersion: string;
            supportedVersions: string[];
            deprecated: boolean;
            /** Format: date-time */
            serverTime: string;
            openApiUrl: string;
            sdk: components["schemas"]["ExternalMetaSdk"];
            headers: components["schemas"]["ExternalMetaHeaders"];
            rateLimit: components["schemas"]["ExternalMetaRateLimit"];
            limits: components["schemas"]["ExternalMetaLimits"];
            deprecationPolicy: components["schemas"]["ExternalDeprecationPolicy"];
            capabilities: string[];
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
        ExternalWebhookCreatedView: {
            webhook: components["schemas"]["ExternalWebhookView"];
            secret: string;
            secretHeader: string;
        };
        ExternalWebhookView: {
            /** Format: int32 */
            id: number | string;
            name: string;
            url: string;
            /** Format: int32 */
            areaId: null | number | string;
            minLevel: components["schemas"]["AlarmLevel"];
            onRaise: boolean;
            onRecover: boolean;
            enabled: boolean;
            headerName: null | string;
            /** Format: int32 */
            timeoutMs: number | string;
            supportsIdempotency: boolean;
        };
        FactoryCalendarVersionView: {
            /** Format: int64 */
            id: number | string;
            /** Format: int64 */
            version: number | string;
            timeZoneId: string;
            /** Format: int64 */
            sourceRevision: number | string;
            definitionHash: string;
            /** Format: int64 */
            createdTs: number | string;
            createdBy: string;
            note: string;
            shifts: components["schemas"]["JsonElement"];
        };
        FieldChange: {
            field: string;
            old: null | string;
            new: null | string;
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
        GatewayAdminInfo: {
            /** Format: int32 */
            id: number | string;
            name: string;
            enabled: boolean;
            connected: boolean;
            /** Format: int64 */
            lastSeenTs: number | string;
            /** Format: int64 */
            leaseUntilTs: number | string;
            agentVersion: null | string;
            appliedRevision: null | string;
            /** Format: int32 */
            deviceCount: number | string;
            /** Format: int64 */
            pendingBatches: number | string;
            /** Format: int64 */
            pendingBytes: number | string;
            /** Format: int64 */
            oldestPendingTs: null | number | string;
            /** Format: int64 */
            inboxBatches: number | string;
            /** Format: int64 */
            inboxBytes: number | string;
            error: null | string;
            currentRevision: string;
            configurationConfirmed: boolean;
            /** Format: int32 */
            enabledDeviceCount: number | string;
            capabilities: string[];
            adminRevision: string;
            /** Format: int64 */
            serverTs: number | string;
            reportedError: null | string;
            inboxError: null | string;
            /** Format: int64 */
            deadLetterBatches: number | string;
            /** Format: int64 */
            deadLetterBytes: number | string;
            storage?: null | components["schemas"]["GatewayStorageReport"];
            health?: null | components["schemas"]["GatewayHostHealth"];
            keyRotation?: null | components["schemas"]["GatewayKeyRotationInfo"];
            lifecycle?: null | components["schemas"]["GatewayLifecycleStatus"];
            certificate?: null | components["schemas"]["GatewayCertificateReport"];
        };
        GatewayAssignmentRequest: {
            /** Format: int32 */
            gatewayId: null | number | string;
            /** Format: int32 */
            expectedGatewayId?: null | number | string;
            /** Format: int64 */
            expectedDisabledSinceTs?: null | number | string;
        };
        GatewayBackfillProgress: {
            state: string;
            /** Format: int64 */
            initialPendingBatches: number | string;
            /** Format: int64 */
            initialPendingBytes: number | string;
            /** Format: int64 */
            totalBatches: number | string;
            /** Format: int64 */
            totalBytes: number | string;
            /** Format: int64 */
            recoveredBatches: number | string;
            /** Format: int64 */
            recoveredBytes: number | string;
            /** Format: int64 */
            pendingBatches: number | string;
            /** Format: int64 */
            pendingBytes: number | string;
            /** Format: double */
            progressRatio: number | string;
            /** Format: double */
            throughputBytesPerSecond: number | string;
            /** Format: double */
            throughputBatchesPerSecond: number | string;
            /** Format: int64 */
            remainingSeconds: null | number | string;
            /** Format: int64 */
            estimatedCompletionTs: null | number | string;
            throughputSource: string;
            /** Format: int64 */
            startedTs: null | number | string;
            /** Format: int64 */
            completedTs: null | number | string;
            /** Format: int64 */
            lastAckTs: null | number | string;
        };
        GatewayBaseline: {
            /** Format: int32 */
            gatewayCount: number | string;
            gateways: components["schemas"]["GatewayRef"][];
            streams: components["schemas"]["GatewayStreamRef"][];
            /** Format: int64 */
            inboxPending: number | string;
            /** Format: int64 */
            inboxDeadLettered: number | string;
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
        GatewayCertificateReport: {
            subject: string;
            thumbprint: string;
            /** Format: int64 */
            notAfterTs: number | string;
            expiringSoon: boolean;
            expired: boolean;
            /** Format: int32 */
            daysRemaining: number | string;
            warning?: null | string;
        };
        GatewayCertificateSubmitRequest: {
            certificate: string;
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
        GatewayConfigurationAuditEntry: {
            /** Format: int64 */
            ts: number | string;
            action: string;
            userName: string;
            result: string;
            revision: null | string;
            details: null | string;
            /** @default false */
            pendingDelivery: boolean;
        };
        GatewayConfigurationAuditReport: {
            /** Format: int32 */
            gatewayId: number | string;
            currentRevision: string;
            appliedRevision: null | string;
            revisions: components["schemas"]["GatewayConfigurationRevisionInfo"][];
            audit: components["schemas"]["GatewayConfigurationAuditEntry"][];
        };
        GatewayConfigurationRevisionInfo: {
            revision: string;
            /** Format: int64 */
            createdTs: number | string;
            /** Format: int32 */
            deviceCount: number | string;
            /** Format: int32 */
            enabledDeviceCount: number | string;
            /** Format: int32 */
            tagCount: number | string;
            current: boolean;
            applied: boolean;
        };
        GatewayCreateRequest: {
            name: string;
        };
        GatewayDiagnosticReport: {
            gateway: components["schemas"]["GatewayAdminInfo"];
            recovery: components["schemas"]["GatewayRecoveryReport"];
            configuration: components["schemas"]["GatewayConfigurationAuditReport"];
            releases: components["schemas"]["GatewayReleaseOperationInfo"][];
            warnings: components["schemas"]["GatewayDiagnosticWarning"][];
            /** Format: int64 */
            generatedTs: number | string;
        };
        GatewayDiagnosticWarning: {
            code: string;
            message: string;
            /** @default Warning */
            severity: string;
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
            lifecycle?: null | components["schemas"]["GatewayLifecycleStatus"];
            certificate?: null | components["schemas"]["GatewayCertificateReport"];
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
            /**
             * Format: int32
             * @default 1
             */
            dataVersion: number | string;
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
        GatewayKeyRotationInfo: {
            phase: string;
            /** Format: int64 */
            requestedTs: number | string;
            /** Format: int64 */
            expiresTs: number | string;
            requestedBy: null | string;
            /** Format: int64 */
            completedTs: null | number | string;
            completedBy: null | string;
        };
        GatewayLifecycleStatus: {
            state: string;
            reason?: null | string;
            currentVersion?: null | string;
            targetVersion?: null | string;
            previousVersion?: null | string;
            operationId?: null | string;
            /**
             * Format: int64
             * @default 0
             */
            updatedTs: number | string;
            detailedState?: null | string;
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
        GatewayQuarantineStatus: {
            /** Format: int32 */
            openCount: number | string;
            /** Format: int32 */
            totalCount: number | string;
            /** Format: int64 */
            oldestOpenTs: null | number | string;
        };
        GatewayRecoveryReport: {
            /** Format: int32 */
            gatewayId: number | string;
            name: string;
            enabled: boolean;
            connected: boolean;
            /** Format: uuid */
            streamId: null | string;
            state: string;
            /** Format: int64 */
            pendingBatches: number | string;
            /** Format: int64 */
            pendingBytes: number | string;
            /** Format: int64 */
            initialPendingBatches: number | string;
            /** Format: int64 */
            initialPendingBytes: number | string;
            /** Format: int64 */
            totalBatches: number | string;
            /** Format: int64 */
            totalBytes: number | string;
            /** Format: int64 */
            recoveredBatches: number | string;
            /** Format: int64 */
            recoveredBytes: number | string;
            /** Format: double */
            progressRatio: number | string;
            /** Format: double */
            throughputBytesPerSecond: number | string;
            /** Format: double */
            throughputBatchesPerSecond: number | string;
            /** Format: int64 */
            estimatedRecoverySeconds: null | number | string;
            /** Format: int64 */
            estimatedCompletionTs: null | number | string;
            /** Format: int64 */
            remainingQueueBytes: number | string;
            /** Format: int64 */
            remainingDiskBytes: number | string;
            /** Format: int64 */
            remainingCapacityBytes: number | string;
            /** Format: int64 */
            remainingCapacitySeconds: null | number | string;
            capacityLimitSource: null | string;
            storagePaused: boolean;
            /** Format: int32 */
            pauseCount: null | number | string;
            /** Format: int64 */
            pausedTotalMs: null | number | string;
            /** Format: int32 */
            gatewayQuarantineOpen: number | string;
            /** Format: int32 */
            gatewayQuarantineTotal: number | string;
            /** Format: int64 */
            oldestQuarantineTs: null | number | string;
            /** Format: int32 */
            centerPendingBatches: number | string;
            /** Format: int64 */
            centerPendingBytes: number | string;
            /** Format: int32 */
            centerDeadLetterBatches: number | string;
            /** Format: int64 */
            centerDeadLetterBytes: number | string;
            /** Format: int64 */
            recentReceivedBatches: number | string;
            /** Format: int64 */
            recentCompletedBatches: number | string;
            /** Format: int64 */
            recentDeadLetteredBatches: number | string;
            uploadBudget: null | components["schemas"]["GatewayUploadBudgetStatus"];
            uploadFlow: null | components["schemas"]["GatewayUploadLaneStats"];
            backfill: null | components["schemas"]["GatewayBackfillProgress"];
            storage: null | components["schemas"]["GatewayStorageReport"];
            /** Format: int64 */
            generatedTs: number | string;
            notes: string[];
        };
        GatewayRef: {
            /** Format: int32 */
            id: number | string;
            name: string;
        };
        GatewayReleaseAcknowledgement: {
            /** Format: uuid */
            operationId: string;
            state: string;
        };
        GatewayReleaseOffer: {
            /** Format: int64 */
            serverTs: number | string;
            operation: null | components["schemas"]["GatewayReleaseOperation"];
            /** Format: uuid */
            activeOperationId?: null | string;
        };
        GatewayReleaseOperation: {
            /** Format: uuid */
            id: string;
            kind: string;
            targetVersion: string;
            releaseId: null | string;
            sha256: null | string;
            /** Format: int64 */
            sizeBytes: null | number | string;
            downloadPath: null | string;
            /** Format: int64 */
            expiresTs: number | string;
            rollbackOnFailure: boolean;
            fromVersion?: null | string;
        };
        GatewayReleaseOperationInfo: {
            /** Format: uuid */
            id: string;
            /** Format: int32 */
            gatewayId: number | string;
            kind: string;
            targetVersion: string;
            fromVersion: null | string;
            releaseId: null | string;
            sha256: null | string;
            /** Format: int64 */
            sizeBytes: null | number | string;
            state: string;
            error: null | string;
            errorCode: null | string;
            rollbackOnFailure: boolean;
            /** Format: int64 */
            createdTs: number | string;
            /** Format: int64 */
            updatedTs: number | string;
            requestedBy: null | string;
            resultVersion?: null | string;
            /** Format: int64 */
            completedTs?: null | number | string;
        };
        GatewayReleasePackageInfo: {
            id: string;
            version: string;
            sha256: string;
            /** Format: int64 */
            sizeBytes: number | string;
            product: string;
            /** Format: int64 */
            uploadedTs: number | string;
            uploadedBy: string;
            /**
             * Format: int32
             * @default 0
             */
            fileCount: number | string;
        };
        GatewayReleaseReport: {
            /** Format: uuid */
            operationId: string;
            phase: string;
            message?: null | string;
            currentVersion?: null | string;
            errorCode?: null | string;
        };
        GatewayRevocationVersionRequest: {
            /** Format: int32 */
            version: number | string;
        };
        GatewayRollbackRequest: {
            reason?: null | string;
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
            /**
             * Format: int64
             * @default 0
             */
            remainingQueueBytes: number | string;
            /**
             * Format: int64
             * @default 0
             */
            remainingDiskBytes: number | string;
            /**
             * Format: int64
             * @default 0
             */
            remainingCapacityBytes: number | string;
            backfill?: null | components["schemas"]["GatewayBackfillProgress"];
            uploadFlow?: null | components["schemas"]["GatewayUploadLaneStats"];
            uploadBudget?: null | components["schemas"]["GatewayUploadBudgetStatus"];
            quarantine?: null | components["schemas"]["GatewayQuarantineStatus"];
        };
        GatewayStreamRef: {
            /** Format: int32 */
            gatewayId: number | string;
            /** Format: uuid */
            streamId: string;
            /** Format: int64 */
            receivedThrough: number | string;
            /** Format: int64 */
            processedThrough: number | string;
        };
        GatewayUpdateRequest: {
            name: string;
            enabled: boolean;
        };
        GatewayUpgradeRequest: {
            releaseId: string;
            /** @default true */
            rollbackOnFailure: boolean;
        };
        GatewayUploadBudgetStatus: {
            /** Format: int32 */
            realtimeIntervalMs: number | string;
            /** Format: int32 */
            backfillIntervalMs: number | string;
            /** Format: int64 */
            backfillBytesPerSecond: number | string;
            /** Format: int32 */
            effectiveBackfillIntervalMs: number | string;
            /** Format: int64 */
            effectiveBackfillBytesPerSecond: number | string;
            centerLoadLevel: string;
            /** Format: double */
            centerLoadScore: number | string;
            /** Format: double */
            backfillThrottleFactor: number | string;
            backfillThrottled: boolean;
            /** Format: int32 */
            realtimeReservedSharePercent: number | string;
            /** Format: int64 */
            throttledWaitMs: number | string;
            /** Format: int64 */
            centerLoadUpdatedTs: number | string;
        };
        GatewayUploadLaneStats: {
            /** Format: int64 */
            windowSeconds: number | string;
            /** Format: int64 */
            realtimeBatches: number | string;
            /** Format: int64 */
            realtimeBytes: number | string;
            /** Format: int64 */
            backfillBatches: number | string;
            /** Format: int64 */
            backfillBytes: number | string;
            /** Format: int64 */
            firstBucketTs: null | number | string;
        };
        GeneratedWorkOrder: {
            /** Format: int32 */
            orderId: number | string;
            reused: boolean;
        };
        GenerationActionCounts: {
            /** Format: int32 */
            add: number | string;
            /** Format: int32 */
            update: number | string;
            /** Format: int32 */
            rename: number | string;
            /** Format: int32 */
            skip: number | string;
            /** Format: int32 */
            unchanged: number | string;
        };
        GenerationApplyRequest: {
            token: string;
            reason?: null | string;
        };
        GenerationApplyResult: {
            batch: components["schemas"]["GenerationBatchView"];
            warnings: string[];
        };
        GenerationBatchView: {
            id: string;
            /** Format: int64 */
            createdTs: number | string;
            createdBy: string;
            note: string;
            strategy: string;
            planned: components["schemas"]["GenerationCounts"];
            actions: components["schemas"]["GenerationActionCounts"];
            /** Format: int32 */
            versionBeforeId: null | number | string;
            /** Format: int32 */
            versionAfterId: null | number | string;
            runtimeReloaded: boolean;
            reloadWarning: null | string;
            /** Format: int64 */
            rolledBackTs: null | number | string;
            rolledBackBy: null | string;
            /** Format: int32 */
            rollbackVersionId: null | number | string;
        };
        GenerationConflict: {
            code: string;
            severity: string;
            target: string;
            message: string;
            fileName?: null | string;
            /** Format: int32 */
            row?: null | number | string;
        };
        GenerationCounts: {
            /** Format: int32 */
            devices: number | string;
            /** Format: int32 */
            assets: number | string;
            /** Format: int32 */
            tags: number | string;
            /** Format: int32 */
            alarmRules: number | string;
            /** Format: int32 */
            screens: number | string;
            /** Format: int32 */
            maintenancePlans: number | string;
            /** Format: int32 */
            testCases: number | string;
        };
        GenerationDiffEntry: {
            section: string;
            key: string;
            action: string;
            changes: components["schemas"]["GenerationFieldChange"][];
            note?: null | string;
        };
        GenerationFieldChange: {
            field: string;
            old: null | string;
            new: null | string;
        };
        GenerationPreview: {
            token: string;
            /** Format: int64 */
            expiresAt: number | string;
            baseFingerprint: string;
            canApply: boolean;
            planned: components["schemas"]["GenerationCounts"];
            actions: components["schemas"]["GenerationActionCounts"];
            sources: components["schemas"]["GenerationSourceSummary"][];
            sections: components["schemas"]["GenerationSectionDiff"][];
            conflicts: components["schemas"]["GenerationConflict"][];
            warnings: string[];
            truncated: boolean;
        };
        GenerationRollbackRequest: {
            reason?: null | string;
        };
        GenerationSectionDiff: {
            section: string;
            label: string;
            /** Format: int32 */
            add: number | string;
            /** Format: int32 */
            update: number | string;
            /** Format: int32 */
            rename: number | string;
            /** Format: int32 */
            skip: number | string;
            /** Format: int32 */
            unchanged: number | string;
            /** Format: int32 */
            total: number | string;
            entries: components["schemas"]["GenerationDiffEntry"][];
            /** @default false */
            truncated: boolean;
        };
        GenerationSourceSummary: {
            fileName: string;
            kind: string;
            label: string;
            /** Format: int32 */
            rows: number | string;
            /** Format: int32 */
            accepted: number | string;
            /** Format: int32 */
            warnings: number | string;
            /** Format: int32 */
            errors: number | string;
        };
        GenerationTemplate: {
            kind: string;
            label: string;
            fileName: string;
            headers: string[];
            sampleRow: string[];
            hint: string;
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
        HaFaultDrillAcceptance: {
            code: string;
            description: string;
            passed: boolean;
            evidence: string;
        };
        HaFaultDrillArchiveEntry: {
            id: string;
            directoryName: string;
            fileName: string;
            markdownFileName: string;
            checksumsFileName: string;
            sha256: string;
            markdownSha256: string;
            /** Format: int64 */
            bytes: number | string;
            /** Format: date-time */
            archivedAt: string;
            ok: boolean;
            /** Format: int32 */
            scenarioCount: number | string;
            /** Format: int64 */
            durationMs: number | string;
            coversFullMatrix: boolean;
        };
        HaFaultDrillCheck: {
            code: string;
            description: string;
            passed: boolean;
            detail: string;
        };
        HaFaultDrillReport: {
            /** Format: int32 */
            version?: number | string;
            id?: string;
            nodeId?: string;
            executedBy?: string;
            environment?: string;
            topology?: string;
            /** Format: date-time */
            startedAt?: string;
            /** Format: date-time */
            completedAt?: string;
            /** Format: int64 */
            durationMs?: number | string;
            ok?: boolean;
            coversFullMatrix?: boolean;
            scenarios?: components["schemas"]["HaFaultDrillScenario"][];
            acceptance?: components["schemas"]["HaFaultDrillAcceptance"][];
            artifacts?: string[];
            summary?: null | string;
        };
        HaFaultDrillScenario: {
            id: string;
            name: string;
            injection: string;
            outcome: string;
            passed: boolean;
            /** Format: int64 */
            durationMs: number | string;
            checks: components["schemas"]["HaFaultDrillCheck"][];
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
        HaIntegrityReviewRequest: {
            itemKey: null | string;
            result: null | string;
            note: null | string;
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
        HistoryArchiveRequest: {
            /** Format: int32 */
            year: null | number | string;
            /** Format: int32 */
            month: null | number | string;
        };
        HistoryArchiveRestoreRequest: {
            targetDirectory: null | string;
            overwrite: null | boolean;
        };
        HistoryBackendCapabilities: {
            providerId: string;
            supportsRaw: boolean;
            supportsFiveMinuteAggregates: boolean;
            supportsHourAggregates: boolean;
            supportsRetentionPreview: boolean;
            supportsArchive: boolean;
            supportsBackupPacking: boolean;
            supportsReplication: boolean;
            supportsIdempotentBatchWrite: boolean;
            supportsCompression: boolean;
            supportsPartitioning: boolean;
            supportsConcurrentQueries: boolean;
            /** @default false */
            experimental: boolean;
        };
        HistoryBackendCapabilityView: {
            key: string;
            name: string;
            supported: boolean;
            experimental: boolean;
            detail: string;
        };
        HistoryBackendStatusView: {
            /** Format: date-time */
            generatedAt: string;
            providerId: string;
            displayName: string;
            experimental: boolean;
            supportLevel: string;
            notice: string;
            capabilities: components["schemas"]["HistoryBackendCapabilities"];
            capabilityItems: components["schemas"]["HistoryBackendCapabilityView"][];
            storageLayout: string;
            partitionStrategy: null | string;
            /** Format: int32 */
            partitionCount: number | string;
            partitions: string[];
            archiveRoot: string;
            /** Format: int32 */
            archiveCount: number | string;
            /** Format: int64 */
            archiveBytes: number | string;
            /** Format: int64 */
            archiveOriginalBytes: number | string;
            /** Format: double */
            archiveCompressionRatio: number | string;
            /** Format: date-time */
            lastArchiveAt: null | string;
            backup: null | components["schemas"]["PostgresBackupStatusView"];
            replication: components["schemas"]["PostgresReplicationStatusView"];
            warnings: string[];
        };
        HistoryBaseline: {
            /** Format: int64 */
            lastSyncTs: number | string;
            /** Format: int64 */
            rowsBehind: number | string;
            /** Format: int64 */
            gapFromTs: null | number | string;
            cursors: {
                [key: string]: number | string;
            };
            cursorChecks: components["schemas"]["HistoryCursorBaseline"][];
            /** Format: int32 */
            lossWindows: number | string;
            /** Format: int64 */
            lossOldestFrom: null | number | string;
            lossItems: components["schemas"]["HistoryLossRef"][];
            /** Format: int64 */
            spoolApproxCount: number | string;
            /** Format: int64 */
            spoolBytes: number | string;
            /** Format: int64 */
            spoolFrom: null | number | string;
            /** Format: int64 */
            spoolTo: null | number | string;
        };
        HistoryCursorBaseline: {
            file: string;
            table: string;
            /** Format: int64 */
            cursor: number | string;
            /** Format: int64 */
            localMaxRowId: null | number | string;
            tailHash: null | string;
            /** Format: int32 */
            tailRows: number | string;
            error?: null | string;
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
            /** Format: int32 */
            deviceId?: null | number | string;
            eventId?: null | string;
            rangeConfidence?: components["schemas"]["HistoryGapRangeConfidence"];
            recoveryStatus?: components["schemas"]["HistoryGapRecoveryStatus"];
            /** Format: int64 */
            lostSamples?: null | number | string;
            /** Format: int64 */
            diagnosticEvents?: null | number | string;
            /** Format: int64 */
            recoveredTs?: null | number | string;
            rangeEstimated?: boolean;
            recovered?: boolean;
        };
        /** @enum {unknown} */
        HistoryGapKind: "BadQuality" | "Missing" | "Rejected" | "SpoolDropped" | "Simulated" | "Disconnected" | "Quarantined" | "SampleRejected" | "GapMarkerRejected" | "DatabaseFailure" | "DeviceOffline" | "InvalidQuality" | "RecoveryPending" | "RecoveryCompleted";
        /**
         * @default Exact
         * @enum {unknown}
         */
        HistoryGapRangeConfidence: "Exact" | "Estimated";
        /**
         * @default None
         * @enum {unknown}
         */
        HistoryGapRecoveryStatus: "None" | "Pending" | "Completed";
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
        HistoryJobAcceptedResponse: {
            jobId: string;
            status: string;
            statusUrl: string;
            resultUrl: string;
            /** Format: int64 */
            estimatedSourceRows: number | string;
            priority: string;
            message: string;
        };
        HistoryJobSnapshot: {
            job: components["schemas"]["HistoryJobView"];
            result: null | components["schemas"]["HistoryRangeResponse"];
        };
        HistoryJobView: {
            jobId: string;
            status: string;
            /** Format: int32 */
            progress: number | string;
            tagIds: (number | string)[];
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            resolution: null | string;
            priority: string;
            createdBy: string;
            /** Format: int64 */
            createdAt: number | string;
            /** Format: int64 */
            startedAt: null | number | string;
            /** Format: int64 */
            completedAt: null | number | string;
            /** Format: int64 */
            cancelledAt: null | number | string;
            /** Format: int64 */
            estimatedSourceRows: number | string;
            /** Format: int32 */
            attempts: number | string;
            failureReason: null | string;
            errorCode: null | string;
            /** Format: int64 */
            resultBytes: number | string;
            /** Format: int32 */
            resultRows: number | string;
            traceId: string;
            resultAvailable: boolean;
            statusUrl: string;
            resultUrl: string;
        };
        HistoryLossRef: {
            kind: string;
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            detail: null | string;
            /** Format: int64 */
            count: null | number | string;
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
        HistoryRawRow: {
            /** Format: int32 */
            tagId: number | string;
            /** Format: int64 */
            ts: number | string;
            /** Format: double */
            value: number | string;
            quality: components["schemas"]["TagQuality"];
            text: null | string;
            simulated: boolean;
        };
        HistoryRawRowsResponse: {
            items: components["schemas"]["HistoryRawRow"][];
            nextCursor: null | string;
            hasMore: boolean;
            /** Format: int32 */
            limit: number | string;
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
        HmiComponentBindingDefinition: {
            key?: string;
            type?: string;
            label?: string;
            required?: boolean;
            dataTypes?: null | string[];
        };
        HmiComponentCatalogSnapshot: {
            /** Format: int64 */
            capturedTs: number | string;
            root: string;
            requireSignature: boolean;
            packages: components["schemas"]["HmiComponentPackageView"][];
            lifecycle: components["schemas"]["HmiComponentLifecycleEntry"][];
        };
        HmiComponentInstalledVersion: {
            version: string;
            manifestSha256: string;
            signatureSha256: null | string;
            signatureVerified: boolean;
            /** Format: int64 */
            installedTs: number | string;
        };
        HmiComponentIssue: {
            code: string;
            message: string;
            nodeId?: null | string;
        };
        HmiComponentLifecycleDefinition: {
            mount?: string;
            update?: string;
            unmount?: string;
            pauseWhenHidden?: boolean;
        };
        HmiComponentLifecycleEntry: {
            componentKey: string;
            activeVersion: null | string;
            previousVersion: null | string;
            enabled: boolean;
            status: string;
            installedVersions: components["schemas"]["HmiComponentInstalledVersion"][];
            lastError: null | string;
            /** Format: int64 */
            updatedTs: number | string;
        };
        HmiComponentManifest: {
            /** Format: int32 */
            schemaVersion?: number | string;
            packageKind?: string;
            id?: string;
            version?: string;
            /** Format: int32 */
            sdkVersion?: number | string;
            minimumHostVersion?: string;
            maximumHostVersion?: null | string;
            name?: string;
            description?: string;
            category?: string;
            kind?: string;
            size?: components["schemas"]["HmiComponentSize"];
            params?: components["schemas"]["HmiComponentParamDefinition"][];
            bindings?: components["schemas"]["HmiComponentBindingDefinition"][];
            permissions?: string[];
            subscription?: components["schemas"]["HmiComponentSubscriptionDefinition"];
            lifecycle?: components["schemas"]["HmiComponentLifecycleDefinition"];
            view?: components["schemas"]["HmiComponentViewNode"];
            i18n?: null | {
                [key: string]: {
                    [key: string]: string;
                };
            };
            themes?: null | {
                [key: string]: {
                    [key: string]: string;
                };
            };
        };
        HmiComponentOperationResult: {
            ok: boolean;
            action: string;
            componentKey: string;
            activeVersion: null | string;
            previousVersion: null | string;
            message: string;
            issues: components["schemas"]["HmiComponentIssue"][];
            lifecycle: null | components["schemas"]["HmiComponentLifecycleEntry"];
            package: null | components["schemas"]["HmiComponentPackageView"];
        };
        HmiComponentPackageView: {
            id: string;
            version: string;
            manifestSha256: string;
            signatureSha256: null | string;
            signatureVerified: boolean;
            active: boolean;
            /** Format: int64 */
            installedTs: number | string;
            manifest: components["schemas"]["HmiComponentManifest"];
        };
        HmiComponentParamDefinition: {
            key?: string;
            type?: string;
            label?: string;
            description?: null | string;
            required?: boolean;
            default?: null | components["schemas"]["JsonElement"];
            options?: null | string[];
            /** Format: double */
            min?: null | number | string;
            /** Format: double */
            max?: null | number | string;
            /** Format: int32 */
            minLength?: null | number | string;
            /** Format: int32 */
            maxLength?: null | number | string;
            pattern?: null | string;
        };
        HmiComponentPrecheckResult: {
            ok: boolean;
            manifest: null | components["schemas"]["HmiComponentManifest"];
            manifestSha256: null | string;
            signatureVerified: boolean;
            issues: components["schemas"]["HmiComponentIssue"][];
        };
        HmiComponentSize: {
            /** Format: double */
            defaultWidth?: number | string;
            /** Format: double */
            defaultHeight?: number | string;
            /** Format: double */
            minWidth?: number | string;
            /** Format: double */
            minHeight?: number | string;
        };
        HmiComponentSubscriptionDefinition: {
            mode?: string;
            /** Format: int32 */
            throttleMs?: number | string;
        };
        HmiComponentViewNode: {
            type?: string;
            text?: null | string;
            binding?: null | string;
            tone?: null | string;
            variant?: null | string;
            align?: null | string;
            justify?: null | string;
            /** Format: double */
            gap?: null | number | string;
            /** Format: double */
            padding?: null | number | string;
            background?: null | string;
            border?: null | string;
            color?: null | string;
            /** Format: double */
            radius?: null | number | string;
            /** Format: double */
            min?: null | number | string;
            /** Format: double */
            max?: null | number | string;
            /** Format: int32 */
            decimals?: null | number | string;
            precisionParam?: null | string;
            showUnit?: null | boolean;
            showQuality?: null | boolean;
            children?: null | components["schemas"]["HmiComponentViewNode"][];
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
        ImprovementRecommendation: {
            /** Format: int32 */
            rank: number | string;
            priority: string;
            category: string;
            stationId: string;
            stationName: string;
            finding: string;
            evidences: string[];
            action: string;
            /** Format: double */
            estimatedGainPercent: null | number | string;
            estimateKind: string;
            validationMethod: string;
            findingBasis: string;
        };
        IncidentDeviceSnapshot: {
            /** Format: int32 */
            deviceId: number | string;
            name: string;
            protocol: string;
            address: null | string;
            online: null | boolean;
            lastError: null | string;
        };
        IncidentEngineeringSnapshot: {
            productVersion: string;
            siteName: string;
            /** Format: int32 */
            configVersionId: null | number | string;
            configContentSha256: null | string;
            configVersionNote: null | string;
            /** Format: int64 */
            configVersionTs: null | number | string;
            recipes: components["schemas"]["IncidentRecipeSnapshot"][];
            screens: components["schemas"]["IncidentScreenSnapshot"][];
            devices: components["schemas"]["IncidentDeviceSnapshot"][];
        };
        IncidentFrameItem: {
            /** Format: int32 */
            tagId: number | string;
            /** Format: double */
            value: null | number | string;
            text: null | string;
            quality: null | components["schemas"]["TagQuality"];
            /** Format: int64 */
            sampleTs: null | number | string;
            simulated: boolean;
            state: string;
            source?: null | string;
            /** Format: int64 */
            configuredPeriodMs?: null | number | string;
            /** Format: int64 */
            actualPeriodMs?: null | number | string;
            /** Format: int64 */
            staleAfterMs?: null | number | string;
            /** Format: int64 */
            ageMs?: null | number | string;
            /** Format: double */
            credibilityScore?: null | number | string;
            credibilityGrade?: null | string;
        };
        IncidentGap: {
            /** Format: int64 */
            fromTs: number | string;
            /** Format: int64 */
            toTs: number | string;
            reason: string;
            detail?: null | string;
            /** Format: int32 */
            tagId?: null | number | string;
        };
        IncidentManifest: {
            id: string;
            formatVersion: string;
            readOnly: boolean;
            /** Format: int64 */
            createdTs: number | string;
            /** Format: int64 */
            windowFromTs: number | string;
            /** Format: int64 */
            windowToTs: number | string;
            trigger: components["schemas"]["IncidentTrigger"];
            precision: components["schemas"]["IncidentPrecision"];
            /** Format: int32 */
            sampleCount: number | string;
            /** Format: int32 */
            tagCount: number | string;
            /** Format: int32 */
            timelineEventCount: number | string;
            gaps: components["schemas"]["IncidentGap"][];
            sourceStatus: components["schemas"]["IncidentSourceStatus"][];
            engineering: components["schemas"]["IncidentEngineeringSnapshot"];
            samplesSha256: string;
            /** @default  */
            manifestSha256: string;
            reportPath?: null | string;
            samplesPath?: null | string;
            timelinePath?: null | string;
            contextPath?: null | string;
            tagProfiles?: components["schemas"]["IncidentTagProfile"][];
            mergedTriggers?: components["schemas"]["IncidentTrigger"][];
        };
        IncidentPackageResponse: {
            manifest: components["schemas"]["IncidentManifest"];
            timeline: components["schemas"]["IncidentTimelineEvent"][];
            /** @default true */
            readOnly: boolean;
        };
        IncidentPrecision: {
            /** Format: int64 */
            nominalSampleIntervalMs?: null | number | string;
            /** Format: int64 */
            actualMinIntervalMs?: null | number | string;
            /** Format: int64 */
            actualMaxIntervalMs?: null | number | string;
            /** Format: int64 */
            actualMedianIntervalMs?: null | number | string;
            /** @default original-sample-timestamp */
            timestampSource: string;
            /** @default false */
            interpolated: boolean;
            /** @default 时间戳全部来自原始采样；缺失区间明确标记，不插值、不重采样、不补齐。 */
            note: string;
        };
        IncidentRecipeSnapshot: {
            /** Format: int32 */
            recipeId: number | string;
            name: string;
            /** Format: int32 */
            versionId: null | number | string;
            version: null | string;
            parameters: {
                [key: string]: string;
            };
        };
        IncidentRecordingTask: {
            captureId: string;
            trigger: components["schemas"]["IncidentTrigger"];
            /** Format: int64 */
            windowFromTs: number | string;
            /** Format: int64 */
            windowToTs: number | string;
            status: string;
            /** Format: int64 */
            createdTs: number | string;
            /** Format: int64 */
            updatedTs: number | string;
            /** Format: int64 */
            sealedTs?: null | number | string;
            /** Format: int64 */
            savedTs?: null | number | string;
            incidentId?: null | string;
            /**
             * Format: int32
             * @default 0
             */
            attempts: number | string;
            lastError?: null | string;
            /** Format: int64 */
            nextRetryTs?: null | number | string;
            runId?: null | string;
        };
        IncidentReplayFrameResponse: {
            /** Format: int64 */
            ts: number | string;
            readOnly: boolean;
            /** Format: double */
            speed: number | string;
            supportedSpeeds: (number | string)[];
            items: components["schemas"]["IncidentFrameItem"][];
            activeGaps: components["schemas"]["IncidentGap"][];
            alarmsSoFar: components["schemas"]["IncidentTimelineEvent"][];
            precision: components["schemas"]["IncidentPrecision"];
            tagProfiles?: null | components["schemas"]["IncidentTagProfile"][];
        };
        IncidentSample: {
            /** Format: int64 */
            ts: number | string;
            /** Format: int32 */
            tagId: number | string;
            /** Format: double */
            value: number | string;
            quality: components["schemas"]["TagQuality"];
            text?: null | string;
            /** @default false */
            simulated: boolean;
            source?: null | string;
            /** Format: int64 */
            sourceTs?: null | number | string;
        };
        IncidentScreenSnapshot: {
            /** Format: int32 */
            screenId: number | string;
            name: string;
            /** Format: int32 */
            publishedVersionId: null | number | string;
            revision: null | string;
        };
        IncidentSourceStatus: {
            source: string;
            available: boolean;
            error?: null | string;
        };
        IncidentTagProfile: {
            /** Format: int32 */
            tagId: number | string;
            /** Format: int64 */
            configuredPeriodMs: null | number | string;
            /** Format: int64 */
            actualPeriodMs: null | number | string;
            /** Format: int64 */
            actualMinIntervalMs: null | number | string;
            /** Format: int64 */
            actualMaxIntervalMs: null | number | string;
            /** Format: int64 */
            samplingJitterMs: null | number | string;
            /** Format: double */
            samplingJitterRatio: null | number | string;
            /** Format: int32 */
            sampleCount: number | string;
            /** Format: int32 */
            gapCount: number | string;
            /** Format: int32 */
            estimatedMissingSamples: number | string;
            /** Format: int64 */
            staleAfterMs: null | number | string;
            /** Format: int64 */
            lastSampleTs: null | number | string;
            /** Format: int64 */
            lastSampleAgeMs: null | number | string;
            staleState: string;
            /** Format: double */
            credibilityScore: number | string;
            credibilityGrade: string;
            credibilityReasons?: null | string[];
        };
        IncidentTaskOverview: {
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            recording: number | string;
            /** Format: int32 */
            pendingSave: number | string;
            /** Format: int32 */
            saved: number | string;
            /** Format: int32 */
            interrupted: number | string;
            tasks: components["schemas"]["IncidentRecordingTask"][];
        };
        IncidentTimelineEvent: {
            /** Format: int64 */
            ts: number | string;
            kind: string;
            source: string;
            title: string;
            detail: string;
            /** Format: int32 */
            tagId?: null | number | string;
            /** Format: int32 */
            deviceId?: null | number | string;
            refId?: null | string;
            /** @default false */
            missingEvidence: boolean;
        };
        IncidentTimelineResponse: {
            events: components["schemas"]["IncidentTimelineEvent"][];
            sourceStatus: components["schemas"]["IncidentSourceStatus"][];
            engineering: components["schemas"]["IncidentEngineeringSnapshot"];
            /** @default true */
            readOnly: boolean;
        };
        IncidentTrendResult: {
            /** Format: int64 */
            fromTs: number | string;
            /** Format: int64 */
            toTs: number | string;
            readOnly: boolean;
            series: components["schemas"]["IncidentTrendSeries"][];
            gaps: components["schemas"]["IncidentGap"][];
            precision: components["schemas"]["IncidentPrecision"];
            tagProfiles?: components["schemas"]["IncidentTagProfile"][];
        };
        IncidentTrendSeries: {
            /** Format: int32 */
            tagId: number | string;
            samples: components["schemas"]["IncidentSample"][];
            profile?: null | components["schemas"]["IncidentTagProfile"];
        };
        IncidentTrigger: {
            kind: string;
            /** Format: int64 */
            triggerTs: number | string;
            reason: string;
            operator?: null | string;
            /** Format: int64 */
            alarmEventId?: null | number | string;
            /** Format: int64 */
            downtimeEventId?: null | number | string;
            /** Format: int32 */
            deviceId?: null | number | string;
            /** Format: int32 */
            tagId?: null | number | string;
        };
        IncidentTriggerAccepted: {
            captureId: string;
            kind: string;
            /** Format: int64 */
            triggerTs: number | string;
            /** Format: int64 */
            windowFromTs: number | string;
            /** Format: int64 */
            windowToTs: number | string;
            status: string;
        };
        IncidentTriggerRequest: {
            reason: string;
            operator?: null | string;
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
        IndustryPackAttachmentStatus: {
            key: string;
            name: string;
            kind: string;
            mediaType: string;
            verified: boolean;
            /** Format: int64 */
            bytes: number | string;
            sha256: string;
        };
        IndustryPackBatchRequest: {
            packId: string;
            targets: string[];
            parametersByTarget?: null | {
                [key: string]: {
                    [key: string]: string;
                };
            };
            manifest?: null | components["schemas"]["IndustryPackManifest"];
        };
        IndustryPackDependency: {
            packId?: string;
            version?: string;
        };
        IndustryPackFieldPreviewRequest: {
            manifest?: null | components["schemas"]["IndustryPackManifest"];
            parameters?: null | {
                [key: string]: string;
            };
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
            industry?: string;
            description?: string;
            parameters?: components["schemas"]["IndustryPackParameter"][];
            dependencies?: components["schemas"]["IndustryPackDependency"][];
            attachments?: components["schemas"]["IndustryPackAttachment"][];
            lifecycle?: null | components["schemas"]["JsonElement"];
            checksum?: string;
            payload?: null | components["schemas"]["ProjectPackage"];
        };
        IndustryPackParameter: {
            key?: string;
            label?: string;
            type?: string;
            default?: null | string;
            required?: boolean;
            pattern?: null | string;
            /** Format: int32 */
            maxLength?: null | number | string;
            /** Format: double */
            min?: null | number | string;
            /** Format: double */
            max?: null | number | string;
            description?: null | string;
        };
        IndustryPackRequest: {
            manifest: components["schemas"]["IndustryPackManifest"];
            baseSha: null | string;
            previewToken?: null | string;
            parameters?: null | {
                [key: string]: string;
            };
        };
        IndustryPackTemplateRequest: {
            parameters: null | {
                [key: string]: string;
            };
            baseSha?: null | string;
            previewToken?: null | string;
        };
        IndustryPackVerification: {
            packId: string;
            name: string;
            version: string;
            source: string;
            /** Format: int32 */
            schemaVersion: number | string;
            minProductVersion: string;
            productVersion: string;
            sourceVerified: boolean;
            versionCompatible: boolean;
            checksumVerified: boolean;
            checksum: string;
            attachments: components["schemas"]["IndustryPackAttachmentStatus"][];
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
        LicenseMachineReplacement: {
            id: string;
            previousMachineId: string;
            newMachineId: string;
            licenseId: string;
            newSiteReceipt: string;
            /** Format: int64 */
            recordedTs: number | string;
            status: string;
            oldSiteDeactivationProof?: null | string;
            /** Format: int64 */
            closedTs?: null | number | string;
            closedBy?: null | string;
            note?: null | string;
        };
        LicenseRenewalRequestBody: {
            purpose: null | string;
            previousMachineId: null | string;
            note: null | string;
        };
        LicenseWriteOffRequest: {
            proof: null | string;
            note: null | string;
        };
        /** @enum {unknown} */
        LineState: "Unknown" | "Running" | "Stopped" | "Fault" | "Setup";
        LineTaktAnalyzeRequest: {
            definitions: null | components["schemas"]["StationDefinition"][];
            samples: null | components["schemas"]["StationCycleSample"][];
            /** Format: int64 */
            from?: null | number | string;
            /** Format: int64 */
            to?: null | number | string;
            /** Format: int64 */
            generatedTs?: null | number | string;
        };
        LineTaktDuplicateGroup: {
            stationId: string;
            /** Format: int64 */
            ts: number | string;
            /** Format: int32 */
            count: number | string;
            /** Format: double */
            keptCycleMs: number | string;
            conflicting: boolean;
            conflictingCycleMs: (number | string)[];
        };
        LineTaktExampleResponse: {
            definitions: components["schemas"]["StationDefinition"][];
            samples: components["schemas"]["StationCycleSample"][];
            source: string;
            note: string;
            readOnly: boolean;
        };
        LineTaktPeriodReport: {
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            /** Format: int64 */
            generatedTs: number | string;
            granularity: string;
            timeZoneId: string;
            shifts: components["schemas"]["LineTaktShiftDefinition"][];
            overall: components["schemas"]["LineTaktReport"];
            periods: components["schemas"]["LineTaktPeriodSlice"][];
            /** Format: int32 */
            unassignedSamples: number | string;
            note: string;
        };
        LineTaktPeriodRequest: {
            definitions: null | components["schemas"]["StationDefinition"][];
            samples: null | components["schemas"]["StationCycleSample"][];
            /** Format: int64 */
            from?: null | number | string;
            /** Format: int64 */
            to?: null | number | string;
            granularity?: null | string;
            shifts?: null | components["schemas"]["LineTaktShiftDefinition"][];
            timeZoneId?: null | string;
            /** Format: int64 */
            generatedTs?: null | number | string;
        };
        LineTaktPeriodSlice: {
            key: string;
            label: string;
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            /** Format: int32 */
            sampleCount: number | string;
            /** Format: int32 */
            rejectedSamples: number | string;
            /** Format: int32 */
            duplicateSamples: number | string;
            /** Format: int32 */
            conflictingDuplicateGroups: number | string;
            /** Format: double */
            lineCycleMs: null | number | string;
            /** Format: double */
            lineP95CycleMs: null | number | string;
            /** Format: double */
            lineOccupiedCycleMs: null | number | string;
            bottleneckStationId: null | string;
            bottleneckStationName: null | string;
            stations: components["schemas"]["LineTaktPeriodStation"][];
        };
        LineTaktPeriodStation: {
            stationId: string;
            name: string;
            /** Format: int32 */
            sampleCount: number | string;
            /** Format: double */
            meanCycleMs: number | string;
            /** Format: double */
            p95CycleMs: number | string;
            /** Format: double */
            meanOccupiedCycleMs: number | string;
            judgement: string;
        };
        LineTaktReport: {
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            /** Format: int64 */
            generatedTs: number | string;
            readOnly: boolean;
            stations: components["schemas"]["StationDefinition"][];
            stats: components["schemas"]["StationCycleStats"][];
            bottleneck: components["schemas"]["BottleneckAssessment"];
            capacity: components["schemas"]["CapacitySimulation"];
            recommendations: components["schemas"]["ImprovementRecommendation"][];
            dataGaps: string[];
            precisionNote: string;
            /** Format: int32 */
            totalSamples: number | string;
            /** Format: int32 */
            rejectedSamples: number | string;
            /** Format: int32 */
            duplicateSamples: number | string;
            /** Format: int32 */
            conflictingDuplicateGroups: number | string;
            duplicateGroups: components["schemas"]["LineTaktDuplicateGroup"][];
        };
        LineTaktSampleImportRequest: {
            samples: components["schemas"]["StationCycleSample"][];
        };
        LineTaktShiftDefinition: {
            id: string;
            name: string;
            /** Format: int32 */
            startMinute: number | string;
            /** Format: int32 */
            endMinute: number | string;
            /**
             * Format: int32
             * @default 127
             */
            days: number | string;
            /** @default true */
            enabled: boolean;
        };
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
        MaintenanceKnowledgeRequest: {
            title: string;
            /** Format: int32 */
            deviceId: null | number | string;
            /** Format: int32 */
            ruleId: null | number | string;
            keywords: null | string;
            cause: null | string;
            action: null | string;
            reference: null | string;
            /** @default true */
            enabled: boolean;
        };
        MaintenanceKnowledgeView: {
            /** Format: int32 */
            id: number | string;
            title: string;
            /** Format: int32 */
            deviceId: null | number | string;
            deviceName: null | string;
            /** Format: int32 */
            ruleId: null | number | string;
            ruleMessage: null | string;
            keywords: string;
            cause: string;
            action: string;
            reference: string;
            enabled: boolean;
            /** Format: int64 */
            updatedTs: number | string;
            updatedBy: string;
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
            /** Format: int64 */
            revision?: number | string;
            /** Format: int64 */
            version?: number | string;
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
            /** Format: int64 */
            revision?: null | number | string;
            /** Format: int64 */
            expectedRevision?: null | number | string;
            /** Format: int64 */
            version?: null | number | string;
            /** Format: int64 */
            expectedVersion?: null | number | string;
            /** Format: int64 */
            expectedUpdatedTs?: null | number | string;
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
            /** Format: int64 */
            revision?: number | string;
            /** Format: int64 */
            version?: number | string;
        };
        ManualConflictResolveRequest: {
            acceptAuto: boolean;
        };
        ManualConflictView: {
            sectionKey: string;
            title: string;
            reason: string;
            baseAutoHash: string;
            newAutoHash: string;
        };
        ManualDocumentSummary: {
            /** Format: int32 */
            id: number | string;
            role: string;
            roleLabel: string;
            title: string;
            status: string;
            /** Format: int32 */
            version: number | string;
            productVersion: string;
            configVersion: string;
            updatedBy: string;
            /** Format: int64 */
            updatedTs: number | string;
            publishedBy: null | string;
            /** Format: int64 */
            publishedTs: null | number | string;
            /** Format: int32 */
            conflictCount: number | string;
            /** Format: int32 */
            sectionCount: number | string;
        };
        ManualDocumentView: {
            /** Format: int32 */
            id: number | string;
            role: string;
            roleLabel: string;
            title: string;
            status: string;
            /** Format: int32 */
            version: number | string;
            productVersion: string;
            configVersion: string;
            configContentHash: string;
            sourceHash: string;
            createdBy: string;
            /** Format: int64 */
            createdTs: number | string;
            updatedBy: string;
            /** Format: int64 */
            updatedTs: number | string;
            publishedBy: null | string;
            /** Format: int64 */
            publishedTs: null | number | string;
            sections: components["schemas"]["ManualSectionView"][];
            conflicts: components["schemas"]["ManualConflictView"][];
            screenshots: components["schemas"]["ManualScreenshotView"][];
        };
        ManualGenerateRequest: {
            role: null | string;
            title: null | string;
        };
        ManualScreenshotView: {
            key: string;
            title: string;
            area: string;
            /** Format: int32 */
            width: number | string;
            /** Format: int32 */
            height: number | string;
            svg: string;
            simulatedValues: components["schemas"]["ManualSimulatedValueView"][];
            note: string;
        };
        ManualSectionUpdateRequest: {
            humanText: null | string;
        };
        ManualSectionView: {
            key: string;
            title: string;
            /** Format: int32 */
            order: number | string;
            requiredPermission: string;
            autoText: string;
            autoHash: string;
            humanText: string;
            baseAutoHash: string;
            hasHumanEdit: boolean;
            conflict: boolean;
            conflictReason: null | string;
            visibleObjects: string[];
        };
        ManualSimulatedValueView: {
            name: string;
            tagRef: string;
            displayValue: string;
            simulated: boolean;
        };
        MetricAlertEvaluation: {
            /** Format: int64 */
            evaluatedTs: number | string;
            /** Format: int32 */
            revision: number | string;
            /** Format: int32 */
            samples: number | string;
            /** Format: int32 */
            rulesEvaluated: number | string;
            findings: components["schemas"]["MetricAlertFinding"][];
        };
        MetricAlertFinding: {
            ruleId: string;
            metric: string;
            labels: string;
            /** Format: double */
            value: number | string;
            comparator: string;
            /** Format: double */
            threshold: number | string;
            severity: string;
            message: string;
        };
        MetricThresholdDocument: {
            /** Format: int32 */
            revision: number | string;
            /** Format: int64 */
            updatedTs: number | string;
            updatedBy: string;
            rules: components["schemas"]["MetricThresholdRule"][];
        };
        MetricThresholdRule: {
            id: string;
            metric: string;
            comparator: string;
            /** Format: double */
            threshold: number | string;
            /** @default warning */
            severity: string;
            /** @default true */
            enabled: boolean;
            description?: null | string;
        };
        MetricThresholdUpdateRequest: {
            /** Format: int32 */
            revision: number | string;
            rules: components["schemas"]["MetricThresholdRule"][];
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
        NotificationChannelStatusView: {
            /** Format: int32 */
            channelId: number | string;
            name: string;
            type: string;
            enabled: boolean;
            status: string;
            /** Format: int32 */
            pending: number | string;
            /** Format: int32 */
            retrying: number | string;
            /** Format: int32 */
            sent24h: number | string;
            /** Format: int32 */
            failed24h: number | string;
            /** Format: int32 */
            deadLetter: number | string;
            /** Format: int32 */
            reassigned24h: number | string;
            /** Format: int64 */
            lastSuccessTs: null | number | string;
            /** Format: int64 */
            lastFailureTs: null | number | string;
            lastError: null | string;
            /** Format: int32 */
            routes: number | string;
            /** Format: int64 */
            revision: number | string;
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
        NotificationOutboxSummary: {
            /** Format: int32 */
            pending: number | string;
            /** Format: int32 */
            retrying: number | string;
            /** Format: int32 */
            sent24h: number | string;
            /** Format: int32 */
            finalFailed: number | string;
            /** Format: int32 */
            deadLetter: number | string;
            /** Format: int32 */
            acknowledgedDeadLetter: number | string;
            /** Format: int32 */
            reassigned24h: number | string;
            /** Format: int32 */
            maxAttempts: number | string;
            /** Format: int32 */
            retryBaseSec: number | string;
            /** Format: int32 */
            retryMaxSec: number | string;
            /** Format: int32 */
            retentionDays: number | string;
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
        OeeDataGap: {
            /** Format: int32 */
            lineId: null | number | string;
            lineName: null | string;
            metric: string;
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            reason: string;
        };
        OeeImprovementEvaluation: {
            /** Format: int32 */
            projectId: number | string;
            name: string;
            type: string;
            /** Format: int32 */
            lineId: number | string;
            lineName: null | string;
            /** Format: int32 */
            deviceId: null | number | string;
            deviceName: null | string;
            description: string;
            /** Format: int64 */
            baselineFrom: number | string;
            /** Format: int64 */
            baselineTo: number | string;
            /** Format: int64 */
            afterFrom: number | string;
            /** Format: int64 */
            afterTo: number | string;
            /** Format: double */
            investmentAmount: number | string;
            status: string;
            /** Format: int64 */
            completedTs: null | number | string;
            currency: string;
            baseline: components["schemas"]["OeeLossCostSummary"];
            after: components["schemas"]["OeeLossCostSummary"];
            /** Format: double */
            baselinePerDay: null | number | string;
            /** Format: double */
            afterPerDay: null | number | string;
            /** Format: double */
            dailySaving: null | number | string;
            /** Format: double */
            annualizedSaving: null | number | string;
            /** Format: double */
            netAnnualBenefit: null | number | string;
            /** Format: double */
            paybackMonths: null | number | string;
            /** Format: double */
            roi: null | number | string;
            /** Format: double */
            baselineOee: null | number | string;
            /** Format: double */
            afterOee: null | number | string;
            /** Format: double */
            oeeDelta: null | number | string;
            verdict: string;
            basis: string;
            realized: boolean;
            dataGaps: string[];
        };
        OeeImprovementProject: {
            /** Format: int32 */
            id: number | string;
            name: string;
            type: string;
            /** Format: int32 */
            lineId: number | string;
            lineName: null | string;
            /** Format: int32 */
            deviceId: null | number | string;
            deviceName: null | string;
            description: string;
            /** Format: int64 */
            baselineFrom: number | string;
            /** Format: int64 */
            baselineTo: number | string;
            /** Format: int64 */
            afterFrom: number | string;
            /** Format: int64 */
            afterTo: number | string;
            /** Format: double */
            investmentAmount: number | string;
            status: string;
            /** Format: int64 */
            completedTs: null | number | string;
            /** Format: int64 */
            createdTs: number | string;
            createdBy: string;
            /** Format: int64 */
            updatedTs: number | string;
            updatedBy: string;
        };
        OeeImprovementProjectDeleteResult: {
            deleted: boolean;
            /** Format: int32 */
            id: number | string;
        };
        OeeImprovementProjectRequest: {
            name: string;
            type: string;
            /** Format: int32 */
            lineId: number | string;
            /** Format: int32 */
            deviceId: null | number | string;
            deviceName: null | string;
            description: null | string;
            /** Format: int64 */
            baselineFrom: number | string;
            /** Format: int64 */
            baselineTo: number | string;
            /** Format: int64 */
            afterFrom: number | string;
            /** Format: int64 */
            afterTo: number | string;
            /** Format: double */
            investmentAmount: number | string;
            status?: null | string;
            /** Format: int64 */
            completedTs?: null | number | string;
        };
        OeeImprovementRecommendation: {
            code: string;
            severity: string;
            category: null | components["schemas"]["OeeLossCostCategory"];
            /** Format: int32 */
            deviceId: null | number | string;
            /** Format: int32 */
            reasonId: null | number | string;
            /** Format: double */
            amount: null | number | string;
            title: string;
            detail: string;
        };
        OeeImprovementReportEnsureResult: {
            generated: boolean;
            month: null | string;
        };
        OeeImprovementReportInfo: {
            month: string;
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            /** Format: int64 */
            generatedTs: number | string;
            currency: string;
            lineIds: (number | string)[];
            /** Format: double */
            estimatedLossAmount: null | number | string;
            /** Format: double */
            estimatedLostUnits: number | string;
            /** Format: int64 */
            durationMs: number | string;
        };
        OeeImprovementReportRecord: {
            month: string;
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            /** Format: int64 */
            generatedTs: number | string;
            currency: string;
            lineIds: (number | string)[];
            summary: components["schemas"]["OeeLossCostSummary"];
            rows: components["schemas"]["OeeLossCostRow"][];
            topReasons: components["schemas"]["OeeLossCostReasonRow"][];
            topDevices: components["schemas"]["OeeLossCostDeviceRow"][];
            projects: components["schemas"]["OeeImprovementEvaluation"][];
            mostValuableProject: null | components["schemas"]["OeeImprovementEvaluation"];
            repairRecoveries: components["schemas"]["OeeRepairRecoveryRow"][];
            recommendations: components["schemas"]["OeeImprovementRecommendation"][];
            gaps: components["schemas"]["OeeLossCostGap"][];
            markdown: string;
        };
        OeeLossAttributionRule: {
            reasonCode: null | string;
            reasonKeyword: null | string;
            category: components["schemas"]["OeeLossCostCategory"];
            note?: null | string;
        };
        OeeLossBreakdownRow: {
            /** Format: int32 */
            rank: number | string;
            key: string;
            lossKind: components["schemas"]["OeeLossKind"];
            /** Format: int32 */
            reasonId: null | number | string;
            reasonCode: null | string;
            reasonName: null | string;
            /** Format: int64 */
            durationMs: number | string;
            /** Format: double */
            minutes: number | string;
            /** Format: double */
            estimatedLostUnits: number | string;
            /** Format: double */
            percent: number | string;
            /** Format: double */
            lostUnitsPercent: number | string;
            /** Format: int32 */
            count: number | string;
            isMicroStop: boolean;
            stations: string[];
            lineIds: (number | string)[];
            eventIds: (number | string)[];
            sourceKind?: null | components["schemas"]["OeeLossKind"];
        };
        /** @enum {unknown} */
        OeeLossCategory: "Availability" | "Performance" | "Quality";
        OeeLossComparison: {
            baseline: components["schemas"]["OeeLossPeriodSummary"];
            current: components["schemas"]["OeeLossPeriodSummary"];
            /** Format: int64 */
            lossMsDelta: number | string;
            /** Format: double */
            lostUnitsDelta: number | string;
            /** Format: double */
            lostUnitsChangePercent: null | number | string;
            /** Format: double */
            lostUnitsPerDayChangePercent: null | number | string;
            /** Format: int32 */
            microStopCountDelta: number | string;
            /** Format: int64 */
            microStopMsDelta: number | string;
            /** Format: double */
            oeeDelta: null | number | string;
            improved: boolean;
            rows: components["schemas"]["OeeLossComparisonRow"][];
            byKind: components["schemas"]["OeeLossComparisonRow"][];
        };
        OeeLossComparisonRow: {
            key: string;
            lossKind: components["schemas"]["OeeLossKind"];
            /** Format: int32 */
            reasonId: null | number | string;
            reasonCode: null | string;
            reasonName: null | string;
            /** Format: int64 */
            baselineMs: number | string;
            /** Format: int64 */
            currentMs: number | string;
            /** Format: int64 */
            deltaMs: number | string;
            /** Format: double */
            baselineLostUnits: number | string;
            /** Format: double */
            currentLostUnits: number | string;
            /** Format: double */
            deltaLostUnits: number | string;
            /** Format: double */
            changePercent: null | number | string;
            status: string;
            improved: boolean;
        };
        /** @enum {unknown} */
        OeeLossCostCategory: "Fault" | "Starved" | "Blocked" | "Changeover" | "Waiting" | "MicroStop" | "SpeedLoss" | "Quality" | "Other";
        OeeLossCostComparison: {
            baseline: components["schemas"]["OeeLossCostSummary"];
            current: components["schemas"]["OeeLossCostSummary"];
            /** Format: double */
            lossAmountDelta: null | number | string;
            /** Format: double */
            lossAmountChangePercent: null | number | string;
            /** Format: double */
            lostUnitsDelta: null | number | string;
            /** Format: double */
            lostUnitsChangePercent: null | number | string;
            /** Format: double */
            oeeDelta: null | number | string;
            improved: boolean;
            rows: components["schemas"]["OeeLossCostComparisonRow"][];
        };
        OeeLossCostComparisonRow: {
            category: components["schemas"]["OeeLossCostCategory"];
            /** Format: int64 */
            baselineMs: number | string;
            /** Format: int64 */
            currentMs: number | string;
            /** Format: double */
            baselineUnits: number | string;
            /** Format: double */
            currentUnits: number | string;
            /** Format: double */
            baselineAmount: null | number | string;
            /** Format: double */
            currentAmount: null | number | string;
            /** Format: double */
            amountDelta: null | number | string;
            /** Format: double */
            amountChangePercent: null | number | string;
            improved: boolean;
        };
        OeeLossCostConfig: {
            /** @default CNY */
            currency: string;
            /** Format: double */
            defaultUnitContributionMargin?: null | number | string;
            /** Format: double */
            defaultUnitScrapCost?: null | number | string;
            /** Format: double */
            defaultUnitRejectCost?: null | number | string;
            rates?: null | components["schemas"]["OeeLossCostRateRule"][];
            attributionRules?: null | components["schemas"]["OeeLossAttributionRule"][];
            /**
             * Format: int64
             * @default 1
             */
            revision: number | string;
            /**
             * Format: int64
             * @default 0
             */
            updatedTs: number | string;
            updatedBy?: null | string;
        };
        OeeLossCostDeviceRow: {
            /** Format: int32 */
            rank: number | string;
            /** Format: int32 */
            deviceId: null | number | string;
            deviceName: string;
            lineIds: (number | string)[];
            lineNames: string[];
            /** Format: int64 */
            durationMs: number | string;
            /** Format: double */
            minutes: number | string;
            /** Format: double */
            estimatedLostUnits: number | string;
            /** Format: double */
            estimatedLossAmount: null | number | string;
            /** Format: double */
            uncostedUnits: number | string;
            topCategory: null | components["schemas"]["OeeLossCostCategory"];
            /** Format: int64 */
            topCategoryMs: number | string;
            /** Format: double */
            percentOfDuration: number | string;
            /** Format: double */
            percentOfAmount: number | string;
        };
        OeeLossCostGap: {
            code: string;
            /** Format: int32 */
            lineId: null | number | string;
            lineName: null | string;
        };
        OeeLossCostInsights: {
            /** Format: int64 */
            asOf: number | string;
            currency: string;
            todayTopCause: null | components["schemas"]["OeeLossCostTopCause"];
            monthTopDevices: components["schemas"]["OeeLossCostDeviceRow"][];
            mostValuableProject: null | components["schemas"]["OeeImprovementEvaluation"];
            todaySummary: null | components["schemas"]["OeeLossCostSummary"];
            monthSummary: null | components["schemas"]["OeeLossCostSummary"];
        };
        OeeLossCostLineRow: {
            /** Format: int32 */
            lineId: number | string;
            lineName: string;
            /** Format: int32 */
            productId: null | number | string;
            /** Format: double */
            unitContributionMargin: null | number | string;
            /** Format: double */
            unitScrapCost: null | number | string;
            /** Format: double */
            unitRejectCost: null | number | string;
            scrapCostFallbackToMargin: boolean;
            rejectCostFallbackToMargin: boolean;
            rateBasis: string;
            /** Format: int64 */
            durationMs: number | string;
            /** Format: double */
            estimatedLostUnits: number | string;
            /** Format: double */
            rejectUnits: number | string;
            /** Format: double */
            scrapUnits: number | string;
            /** Format: double */
            estimatedLossAmount: null | number | string;
            /** Format: double */
            uncostedUnits: number | string;
        };
        OeeLossCostRateRule: {
            /** Format: int32 */
            lineId: null | number | string;
            /** Format: int32 */
            productId: null | number | string;
            /** Format: double */
            unitContributionMargin: null | number | string;
            /** Format: double */
            unitScrapCost: null | number | string;
            /** Format: double */
            unitRejectCost: null | number | string;
            note?: null | string;
        };
        OeeLossCostReasonRow: {
            /** Format: int32 */
            rank: number | string;
            category: components["schemas"]["OeeLossCostCategory"];
            key: string;
            /** Format: int32 */
            reasonId: null | number | string;
            reasonCode: null | string;
            reasonName: null | string;
            /** Format: int64 */
            durationMs: number | string;
            /** Format: double */
            minutes: number | string;
            /** Format: double */
            estimatedLostUnits: number | string;
            /** Format: double */
            estimatedLossAmount: null | number | string;
            /** Format: double */
            uncostedUnits: number | string;
            /** Format: double */
            percentOfAmount: number | string;
            /** Format: double */
            percentOfUnits: number | string;
            /** Format: int32 */
            count: number | string;
            attribution: string;
        };
        OeeLossCostReport: {
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            /** Format: int64 */
            asOf: number | string;
            currency: string;
            summary: components["schemas"]["OeeLossCostSummary"];
            rows: components["schemas"]["OeeLossCostRow"][];
            reasons: components["schemas"]["OeeLossCostReasonRow"][];
            devices: components["schemas"]["OeeLossCostDeviceRow"][];
            lines: components["schemas"]["OeeLossCostLineRow"][];
            gaps: components["schemas"]["OeeLossCostGap"][];
            comparison?: null | components["schemas"]["OeeLossCostComparison"];
            /** @default false */
            usedRollups: boolean;
            /**
             * Format: int64
             * @default 0
             */
            detailFrom: number | string;
        };
        OeeLossCostRow: {
            /** Format: int32 */
            rank: number | string;
            category: components["schemas"]["OeeLossCostCategory"];
            /** Format: int64 */
            durationMs: number | string;
            /** Format: double */
            minutes: number | string;
            /** Format: double */
            estimatedLostUnits: number | string;
            /** Format: double */
            estimatedLossAmount: null | number | string;
            /** Format: double */
            uncostedUnits: number | string;
            /** Format: double */
            percentOfAmount: number | string;
            /** Format: double */
            percentOfUnits: number | string;
            /** Format: int32 */
            count: number | string;
            attribution: string;
            isQuality: boolean;
            sources: string[];
        };
        OeeLossCostSummary: {
            currency: string;
            /** Format: int64 */
            durationMs: number | string;
            /** Format: double */
            minutes: number | string;
            /** Format: double */
            estimatedLostUnits: number | string;
            /** Format: double */
            estimatedLossAmount: null | number | string;
            /** Format: double */
            uncostedUnits: number | string;
            /** Format: double */
            qualityLostUnits: number | string;
            /** Format: double */
            qualityLossAmount: null | number | string;
            /** Format: double */
            downtimeLossAmount: null | number | string;
            /** Format: double */
            speedLossAmount: null | number | string;
            /** Format: double */
            lossTimePercentOfPlanned: number | string;
            /** Format: int64 */
            plannedMs: number | string;
            /** Format: double */
            oee: null | number | string;
        };
        OeeLossCostTopCause: {
            day: string;
            category: components["schemas"]["OeeLossCostCategory"];
            /** Format: int32 */
            reasonId: null | number | string;
            reasonCode: null | string;
            reasonName: null | string;
            /** Format: int64 */
            durationMs: number | string;
            /** Format: double */
            minutes: number | string;
            /** Format: double */
            estimatedLostUnits: number | string;
            /** Format: double */
            estimatedLossAmount: null | number | string;
            /** Format: double */
            percentOfAmount: number | string;
            /** Format: double */
            uncostedUnits: number | string;
        };
        OeeLossDailyBucket: {
            day: string;
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            /** Format: int64 */
            durationMs: number | string;
            /** Format: double */
            estimatedLostUnits: number | string;
            /** Format: double */
            oee: null | number | string;
            topLossKind: null | components["schemas"]["OeeLossKind"];
            ranking: components["schemas"]["OeeLossDailyRankRow"][];
        };
        OeeLossDailyRankRow: {
            /** Format: int32 */
            rank: number | string;
            lossKind: components["schemas"]["OeeLossKind"];
            /** Format: int32 */
            reasonId: null | number | string;
            reasonCode: null | string;
            reasonName: null | string;
            /** Format: int64 */
            durationMs: number | string;
            /** Format: double */
            minutes: number | string;
            /** Format: double */
            estimatedLostUnits: number | string;
            /** Format: double */
            percent: number | string;
            /** Format: double */
            lostUnitsPercent: number | string;
        };
        OeeLossDeviceRow: {
            /** Format: int32 */
            rank: number | string;
            /** Format: int32 */
            deviceId: null | number | string;
            deviceName: string;
            lineIds: (number | string)[];
            lineNames: string[];
            /** Format: int64 */
            durationMs: number | string;
            /** Format: double */
            minutes: number | string;
            /** Format: double */
            estimatedLostUnits: number | string;
            /** Format: double */
            percent: number | string;
            /** Format: double */
            lostUnitsPercent: number | string;
            /** Format: int32 */
            microStopCount: number | string;
            /** Format: int64 */
            microStopMs: number | string;
            topLossKind: null | components["schemas"]["OeeLossKind"];
            /** Format: double */
            oee: null | number | string;
            /** Format: int64 */
            plannedMs: number | string;
            /** Format: int64 */
            runMs: number | string;
            /** Format: int64 */
            downMs: number | string;
            /** Format: double */
            good: number | string;
            /** Format: double */
            total: number | string;
        };
        /** @enum {unknown} */
        OeeLossKind: "Fault" | "Starved" | "Blocked" | "Changeover" | "Waiting" | "MicroStop" | "SpeedLoss" | "Other";
        OeeLossKindRow: {
            lossKind: components["schemas"]["OeeLossKind"];
            /** Format: int64 */
            durationMs: number | string;
            /** Format: double */
            minutes: number | string;
            /** Format: double */
            estimatedLostUnits: number | string;
            /** Format: double */
            percent: number | string;
            /** Format: double */
            lostUnitsPercent: number | string;
            /** Format: int32 */
            count: number | string;
            reasons: components["schemas"]["OeeLossBreakdownRow"][];
        };
        OeeLossKindSlice: {
            lossKind: components["schemas"]["OeeLossKind"];
            /** Format: int64 */
            durationMs: number | string;
            /** Format: double */
            estimatedLostUnits: number | string;
            /** Format: double */
            percent: number | string;
            /** Format: int32 */
            count: number | string;
        };
        OeeLossLineSummary: {
            /** Format: int32 */
            lineId: number | string;
            lineName: string;
            /** Format: int32 */
            areaId: null | number | string;
            /** Format: int32 */
            deviceId: null | number | string;
            deviceName: null | string;
            /** Format: int32 */
            productId: null | number | string;
            /** Format: int64 */
            plannedMs: number | string;
            /** Format: int64 */
            runMs: number | string;
            /** Format: int64 */
            downMs: number | string;
            /** Format: double */
            good: number | string;
            /** Format: double */
            reject: number | string;
            /** Format: double */
            scrap: number | string;
            /** Format: double */
            total: number | string;
            /** Format: double */
            oee: null | number | string;
            /** Format: double */
            idealCycleSec: number | string;
            /** Format: int64 */
            lossMs: number | string;
            /** Format: double */
            downLostUnits: number | string;
            /** Format: int64 */
            speedLossMs: number | string;
            /** Format: double */
            speedLostUnits: number | string;
            /** Format: double */
            lostUnits: number | string;
        };
        OeeLossMetrics: {
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            /** Format: int64 */
            plannedMs: number | string;
            /** Format: int64 */
            runMs: number | string;
            /** Format: int64 */
            downMs: number | string;
            /** Format: int64 */
            plannedDownMs: number | string;
            /** Format: int64 */
            faultMs: number | string;
            /** Format: int64 */
            setupMs: number | string;
            /** Format: int64 */
            excludedMs: number | string;
            /** Format: int64 */
            outsideMs: number | string;
            /** Format: double */
            good: number | string;
            /** Format: double */
            reject: number | string;
            /** Format: double */
            scrap: number | string;
            /** Format: double */
            total: number | string;
            /** Format: double */
            availability: null | number | string;
            /** Format: double */
            performance: null | number | string;
            /** Format: double */
            performanceRaw: null | number | string;
            /** Format: double */
            quality: null | number | string;
            /** Format: double */
            oee: null | number | string;
            /** Format: double */
            idealCycleSec: null | number | string;
            /** Format: double */
            idealSeconds: number | string;
            /** Format: double */
            target: number | string;
            performanceOver100: boolean;
            performanceClamped: boolean;
            /** Format: int64 */
            lossMs: number | string;
            /** Format: int64 */
            downLossMs: number | string;
            /** Format: double */
            estimatedLostUnits: number | string;
            /** Format: int64 */
            speedLossMs: number | string;
            /** Format: double */
            speedLostUnits: number | string;
            /** Format: int32 */
            microStopCount: number | string;
            /** Format: int64 */
            microStopMs: number | string;
            /** Format: double */
            lossTimePercentOfPlanned: number | string;
        };
        OeeLossMicroStopSummary: {
            /** Format: int32 */
            thresholdMs: number | string;
            /** Format: int32 */
            count: number | string;
            /** Format: int64 */
            totalMs: number | string;
            /** Format: double */
            avgMs: number | string;
            /** Format: int64 */
            maxMs: number | string;
            /** Format: double */
            estimatedLostUnits: number | string;
            /** Format: double */
            percentOfLossTime: number | string;
            reasons: components["schemas"]["OeeLossBreakdownRow"][];
            recent: components["schemas"]["OeeLossSegment"][];
        };
        OeeLossPeriodSummary: {
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            /** Format: double */
            hours: number | string;
            /** Format: int64 */
            lossMs: number | string;
            /** Format: double */
            lostUnits: number | string;
            /** Format: double */
            lostUnitsPerDay: number | string;
            /** Format: double */
            oee: null | number | string;
            /** Format: int32 */
            microStopCount: number | string;
            /** Format: int64 */
            microStopMs: number | string;
            /** Format: int64 */
            speedLossMs: number | string;
            /** Format: double */
            speedLostUnits: number | string;
            /** Format: int64 */
            plannedMs: number | string;
            /** Format: int64 */
            runMs: number | string;
            /** Format: double */
            total: number | string;
        };
        OeeLossReport: {
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            /** Format: int64 */
            asOf: number | string;
            metrics: components["schemas"]["OeeLossMetrics"];
            thresholds: components["schemas"]["OeeThresholds"];
            byKind: components["schemas"]["OeeLossKindRow"][];
            breakdown: components["schemas"]["OeeLossBreakdownRow"][];
            top3: components["schemas"]["OeeLossBreakdownRow"][];
            microStops: components["schemas"]["OeeLossMicroStopSummary"];
            stations: components["schemas"]["OeeLossStationRow"][];
            bottlenecks: components["schemas"]["OeeLossStationRow"][];
            byDevice: components["schemas"]["OeeLossDeviceRow"][];
            byShift: components["schemas"]["OeeLossShiftRow"][];
            dailyRankings: components["schemas"]["OeeLossDailyBucket"][];
            timeBuckets: components["schemas"]["OeeLossTimeBucketRow"][];
            timeBucketGranularity: string;
            segments: components["schemas"]["OeeLossSegment"][];
            sourceEvents: components["schemas"]["OeeLossTraceEvent"][];
            dataGaps: components["schemas"]["OeeDataGap"][];
            comparison?: null | components["schemas"]["OeeLossComparison"];
            /**
             * Format: int64
             * @default 0
             */
            detailFrom: number | string;
            /** @default false */
            usedRollups: boolean;
            speedSegments?: components["schemas"]["OeeLossSegment"][];
            lines?: components["schemas"]["OeeLossLineSummary"][];
        };
        OeeLossSegment: {
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            /** Format: int64 */
            durationMs: number | string;
            lossKind: components["schemas"]["OeeLossKind"];
            sourceKind: components["schemas"]["OeeLossKind"];
            /** Format: int32 */
            lineId: number | string;
            lineName: string;
            /** Format: int32 */
            deviceId: null | number | string;
            deviceName: null | string;
            station: string;
            stationAttributed: boolean;
            /** Format: int32 */
            shiftId: null | number | string;
            shiftName: null | string;
            day: null | string;
            /** Format: int32 */
            reasonId: null | number | string;
            reasonCode: null | string;
            reasonName: null | string;
            state: null | string;
            isPlanned: boolean;
            isMicroStop: boolean;
            /** Format: int64 */
            primaryEventId: null | number | string;
            eventIds: (number | string)[];
            source: null | string;
            note: null | string;
            rawCode: null | string;
            /** Format: double */
            estimatedLostUnits: number | string;
            /** Format: double */
            idealCycleSec: number | string;
        };
        OeeLossShiftRow: {
            /** Format: int32 */
            shiftId: null | number | string;
            shiftName: string;
            /** Format: int64 */
            durationMs: number | string;
            /** Format: double */
            estimatedLostUnits: number | string;
            /** Format: double */
            percent: number | string;
            /** Format: double */
            lostUnitsPercent: number | string;
            /** Format: int32 */
            microStopCount: number | string;
            /** Format: int64 */
            microStopMs: number | string;
            byKind: components["schemas"]["OeeLossKindSlice"][];
        };
        OeeLossStationRow: {
            /** Format: int32 */
            rank: number | string;
            station: string;
            /** Format: int32 */
            lineId: null | number | string;
            lineName: null | string;
            /** Format: int32 */
            deviceId: null | number | string;
            deviceName: null | string;
            /** Format: int64 */
            durationMs: number | string;
            /** Format: double */
            minutes: number | string;
            /** Format: double */
            estimatedLostUnits: number | string;
            /** Format: double */
            percent: number | string;
            /** Format: double */
            lostUnitsPercent: number | string;
            /** Format: int32 */
            count: number | string;
            /** Format: int32 */
            microStopCount: number | string;
            /** Format: int64 */
            microStopMs: number | string;
            stationAttributed: boolean;
            topLossKind: null | components["schemas"]["OeeLossKind"];
            topReason: null | string;
            /** Format: int64 */
            topReasonMs: number | string;
            /** Format: double */
            oee: null | number | string;
            isBottleneck: boolean;
            basis: string;
        };
        OeeLossTimeBucketRow: {
            /** Format: int64 */
            from: number | string;
            /** Format: int64 */
            to: number | string;
            label: string;
            /** Format: int64 */
            durationMs: number | string;
            /** Format: double */
            estimatedLostUnits: number | string;
            /** Format: double */
            percent: number | string;
            /** Format: int32 */
            microStopCount: number | string;
            topLossKind: null | components["schemas"]["OeeLossKind"];
            byKind: components["schemas"]["OeeLossKindSlice"][];
        };
        OeeLossTraceEvent: {
            /** Format: int64 */
            id: number | string;
            /** Format: int32 */
            lineId: number | string;
            lineName: null | string;
            /** Format: int64 */
            startTs: number | string;
            /** Format: int64 */
            endTs: null | number | string;
            state: string;
            source: string;
            /** Format: int32 */
            reasonId: null | number | string;
            reasonCode: null | string;
            reasonName: null | string;
            isPlanned: boolean;
            rawCode: null | string;
            note: null | string;
            confirmed: boolean;
            createdBy: null | string;
            /** Format: int64 */
            durationMs: number | string;
        };
        OeeRecomputeRequest: {
            from?: null | string;
            to?: null | string;
            /** Format: int32 */
            areaId?: null | number | string;
            /** Format: int32 */
            lineId?: null | number | string;
            /** Format: int64 */
            baselineVersionId?: null | number | string;
            /** Format: int64 */
            candidateVersionId?: null | number | string;
        };
        OeeRepairRecoveryBucket: {
            /** Format: int64 */
            bucketTs: number | string;
            /** Format: int64 */
            bucketEndTs: number | string;
            /** Format: double */
            goodUnits: number | string;
            /** Format: double */
            runMs: number | string;
            /** Format: double */
            unitsPerHour: null | number | string;
            /** Format: double */
            recoveryPercent: null | number | string;
        };
        OeeRepairRecoveryRow: {
            /** Format: int64 */
            eventId: number | string;
            /** Format: int32 */
            lineId: number | string;
            lineName: string;
            /** Format: int32 */
            deviceId: null | number | string;
            deviceName: null | string;
            reasonName: null | string;
            /** Format: int64 */
            faultStartTs: number | string;
            /** Format: int64 */
            repairEndTs: number | string;
            /** Format: double */
            repairMinutes: number | string;
            /** Format: double */
            baselineUnitsPerHour: null | number | string;
            /** Format: double */
            firstHourUnitsPerHour: null | number | string;
            /** Format: double */
            postAvgUnitsPerHour: null | number | string;
            /** Format: double */
            firstHourRecoveryPercent: null | number | string;
            /** Format: double */
            avgRecoveryPercent: null | number | string;
            /** Format: int64 */
            timeToRecoverMs: null | number | string;
            status: string;
            basis: string;
            sustained: boolean;
            buckets: components["schemas"]["OeeRepairRecoveryBucket"][];
        };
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
            /** Format: int32 */
            microStopMaxSec?: number | string;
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
        PlanEntry: {
            section?: string;
            key?: string;
            finalKey?: string;
            action?: string;
            areas?: string[];
            changes?: components["schemas"]["FieldChange"][];
        };
        PlatformCapabilitiesSnapshot: {
            operatingSystem: string;
            runtime: string;
            capabilities: components["schemas"]["ProtocolCapability"][];
        };
        PostgresBackupFileView: {
            fileName: string;
            /** Format: int64 */
            bytes: number | string;
            sha256: string;
            /** Format: date-time */
            createdAt: string;
            /** Format: int64 */
            totalRows: number | string;
            verified: boolean;
            problem: null | string;
        };
        PostgresBackupResult: {
            backupId: string;
            fileName: string;
            filePath: string;
            sha256: string;
            /** Format: int64 */
            bytes: number | string;
            /** Format: date-time */
            createdAt: string;
            /** Format: int64 */
            totalRows: number | string;
            tables: components["schemas"]["PostgresBackupTableResult"][];
        };
        PostgresBackupStatusView: {
            /** Format: date-time */
            lastSuccessfulBackupAt: null | string;
            lastBackupFileName: null | string;
            lastBackupSha256: null | string;
            /** Format: int64 */
            lastBackupBytes: null | number | string;
            /** Format: int64 */
            lastBackupTotalRows: null | number | string;
            /** Format: date-time */
            lastBackupVerifiedAt: null | string;
            lastBackupVerifyOk: null | boolean;
            /** Format: date-time */
            lastRestoreDrillAt: null | string;
            lastRestoreDrillOk: null | boolean;
            lastRestoreDrillDatabase: null | string;
            /** Format: int64 */
            lastRestoreDrillDurationMs: null | number | string;
            lastRestoreDrillError: null | string;
            /** Format: double */
            lastBackupAgeHours: null | number | string;
            backupOverdue: boolean;
            backupExpired: boolean;
            /** Format: int32 */
            backupFileCount: number | string;
            /** Format: int64 */
            totalBackupBytes: number | string;
            backups: components["schemas"]["PostgresBackupFileView"][];
            warnings: string[];
        };
        PostgresBackupTableResult: {
            table: string;
            /** Format: int64 */
            rowCount: number | string;
            /** Format: int64 */
            payloadBytes: number | string;
            payloadSha256: string;
            months: string[];
        };
        PostgresBackupTableVerification: {
            table: string;
            hashOk: boolean;
            countOk: boolean;
            /** Format: int64 */
            expectedRows: number | string;
            /** Format: int64 */
            actualRows: number | string;
            /** Format: int64 */
            payloadBytes: number | string;
            expectedSha256: string;
            actualSha256: string;
            problems: string[];
        };
        PostgresBackupVerification: {
            fileName: string;
            filePath: string;
            ok: boolean;
            fileHashOk: boolean;
            manifestOk: boolean;
            tables: components["schemas"]["PostgresBackupTableVerification"][];
            problems: string[];
            actualSha256: string;
            expectedSha256: null | string;
            /** Format: date-time */
            checkedAt: string;
        };
        PostgresReplicationStatusView: {
            isInRecovery: boolean;
            role: string;
            /** Format: int32 */
            connectedStandbys: number | string;
            syncState: null | string;
            /** Format: int64 */
            replicationLagBytes: null | number | string;
            plan: string;
            notes: string[];
        };
        PostgresRestoreDrillResult: {
            backupFileName: string;
            ok: boolean;
            temporaryDatabase: string;
            /** Format: int64 */
            durationMs: number | string;
            restore: null | components["schemas"]["PostgresRestoreResult"];
            problems: string[];
            /** Format: date-time */
            finishedAt: string;
        };
        PostgresRestoreResult: {
            fileName: string;
            ok: boolean;
            targetDatabase: string;
            /** Format: date-time */
            startedAt: string;
            /** Format: date-time */
            finishedAt: string;
            /** Format: int64 */
            durationMs: number | string;
            tables: components["schemas"]["PostgresRestoreTableVerification"][];
            problems: string[];
        };
        PostgresRestoreTableVerification: {
            table: string;
            /** Format: int64 */
            expectedRows: number | string;
            /** Format: int64 */
            actualRows: number | string;
            rowCountOk: boolean;
            expectedSha256: string;
            actualSha256: string;
            checksumOk: boolean;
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
        ProjectAcceptanceAuthorizationRequest: {
            kind: string;
            /** Format: int32 */
            tagId: null | number | string;
            authorizedBy: string;
            reason?: null | string;
            /** Format: int32 */
            validMinutes?: null | number | string;
        };
        ProjectAcceptanceBinding: {
            softwareVersion: string;
            configVersion: string;
            configContentHash: string;
            configHash: string;
            snapshotHash: string;
            dataHash: string;
            resultHash: string;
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
            /**
             * Format: int32
             * @default 0
             */
            notExecuted: number | string;
            /**
             * Format: int32
             * @default 0
             */
            notApplicable: number | string;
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
            /** @default readonly */
            execution: string;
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
        ProjectAcceptanceDeviceAction: {
            planKey: string;
            kind: string;
            name: string;
            targetType: string;
            targetId: null | string;
            targetName: null | string;
            status: string;
            detail: string;
            recordId: null | string;
            authorizationId: null | string;
            authorizedBy: null | string;
            siteConfirmedBy: null | string;
            /** Format: int64 */
            checkedTs: null | number | string;
            checkedBy: null | string;
            productVersion: null | string;
            configVersion: null | string;
        };
        ProjectAcceptanceDeviceActionAuthorization: {
            id: string;
            kind: string;
            targetType: string;
            targetId: string;
            targetName: string;
            requestedBy: string;
            authorizedBy: string;
            reason: string;
            /** Format: int64 */
            createdTs: number | string;
            /** Format: int64 */
            expiresTs: number | string;
            status: string;
            /** Format: int64 */
            consumedTs?: null | number | string;
            consumedBy?: null | string;
            consumedByRecordId?: null | string;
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
            /** @default fat */
            phase: string;
            /** @default  */
            configContentHash: string;
            binding?: null | components["schemas"]["ProjectAcceptanceBinding"];
            deviceActions?: null | components["schemas"]["ProjectAcceptanceDeviceAction"][];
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
            /** @default fat */
            phase: string;
            /**
             * Format: int32
             * @default 0
             */
            notExecuted: number | string;
            /**
             * Format: int32
             * @default 0
             */
            notApplicable: number | string;
            /**
             * Format: int32
             * @default 0
             */
            deviceActionsPending: number | string;
        };
        ProjectAcceptanceSiteConditions: {
            fieldPersonnelPresent: boolean;
            equipmentInSafeState: boolean;
            siteConditionsChecked: boolean;
            confirmedBy: string;
            note?: null | string;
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
            /**
             * Format: int32
             * @default 0
             */
            notExecuted: number | string;
            /**
             * Format: int32
             * @default 0
             */
            notApplicable: number | string;
            /**
             * Format: int32
             * @default 0
             */
            deviceActions: number | string;
            /**
             * Format: int32
             * @default 0
             */
            deviceActionsPassed: number | string;
            /**
             * Format: int32
             * @default 0
             */
            deviceActionsFailed: number | string;
            /**
             * Format: int32
             * @default 0
             */
            deviceActionsNotExecuted: number | string;
            /**
             * Format: int32
             * @default 0
             */
            deviceActionsNotApplicable: number | string;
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
            /** @default  */
            configVersion: string;
            /** @default  */
            configContentHash: string;
            authorizationId?: null | string;
            authorizedBy?: null | string;
            /** @default false */
            siteConditionsConfirmed: boolean;
            siteConfirmedBy?: null | string;
            siteConditionNote?: null | string;
        };
        ProjectAcceptanceWriteTestRequest: {
            /** Format: int32 */
            tagId: number | string;
            /** Format: double */
            value: number | string;
            confirm: boolean;
            authorizationId?: null | string;
            siteConditions?: null | components["schemas"]["ProjectAcceptanceSiteConditions"];
        };
        ProjectApplyResult: {
            plan: components["schemas"]["ProjectPlan"];
            baseSha: string;
            errors: string[];
            forbidden: string[];
            warnings: string[];
            /** Format: int32 */
            versionId: null | number | string;
            previewToken?: null | string;
            publish?: null | components["schemas"]["ProjectPublishInfo"];
            verification?: null | components["schemas"]["ProjectRollbackVerification"];
            pack?: null | components["schemas"]["IndustryPackVerification"];
            deletedTagReferences?: null | components["schemas"]["ProjectDeletedTagReference"][];
            compatibilityUpgrades?: null | string[];
            versionIntegrityError?: null | string;
            changeReason?: null | string;
            operator?: null | string;
            precheck?: null | components["schemas"]["ProjectPrecheck"];
            templateParameters?: null | {
                [key: string]: string;
            };
        };
        ProjectCloneCommitResult: {
            apply: components["schemas"]["ProjectApplyResult"];
            /** Format: int32 */
            recordId: null | number | string;
            mappings: components["schemas"]["ProjectCloneMapping"][];
            safety: components["schemas"]["ProjectCloneSafety"];
        };
        ProjectCloneExcluded: {
            section: string;
            sectionLabel: string;
            /** Format: int32 */
            count: number | string;
            reason: string;
        };
        ProjectCloneExternalConnection: {
            section: string;
            key: string;
            protocol: string;
            host: string;
            /** Format: int32 */
            port: number | string;
            stationNumber: string;
            enabledAfterClone: boolean;
        };
        ProjectCloneMapping: {
            section: string;
            sectionLabel: string;
            sourceKey: string;
            targetKey: string;
            action: string;
            actionLabel: string;
            areas: string[];
            manualReview: string[];
        };
        ProjectClonePendingBinding: {
            section: string;
            key: string;
            field: string;
            reason: string;
        };
        ProjectClonePreview: {
            packId: string;
            packName: string;
            packVersion: string;
            packSource: string;
            packChecksum: string;
            parameters: {
                [key: string]: string;
            };
            baseSha: string;
            previewToken: null | string;
            mappings: components["schemas"]["ProjectCloneMapping"][];
            summary: components["schemas"]["ProjectCloneSummary"];
            pendingBindings: components["schemas"]["ProjectClonePendingBinding"][];
            externalConnections: components["schemas"]["ProjectCloneExternalConnection"][];
            excludedSections: components["schemas"]["ProjectCloneExcluded"][];
            safety: components["schemas"]["ProjectCloneSafety"];
            warnings: string[];
            errors: string[];
            forbidden: string[];
            ready: boolean;
        };
        ProjectCloneRequest: {
            packId: string;
            parameters?: null | {
                [key: string]: string;
            };
            baseSha?: null | string;
            previewToken?: null | string;
        };
        ProjectCloneSafety: {
            devicesDisabled: boolean;
            /** Format: int32 */
            devices: number | string;
            calcJobsDisabled: boolean;
            /** Format: int32 */
            calcJobs: number | string;
            writeControlDisabled: boolean;
            /** Format: int32 */
            controlItems: number | string;
            excludedSections: components["schemas"]["ProjectCloneExcluded"][];
            notes: string[];
        };
        ProjectCloneSummary: {
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            added: number | string;
            /** Format: int32 */
            reused: number | string;
            /** Format: int32 */
            conflicts: number | string;
            /** Format: int32 */
            excluded: number | string;
            /** Format: int32 */
            pendingBindings: number | string;
            /** Format: int32 */
            manualReviews: number | string;
        };
        ProjectDeletedTagReference: {
            tagKey: string;
            tagName: string;
            references: components["schemas"]["ProjectTagReferenceLocation"][];
            locations?: null | string[];
        };
        ProjectDeviceConnectionState: {
            /** Format: int32 */
            id: number | string;
            name: string;
            enabled: boolean;
            online: boolean;
            error: null | string;
            /** Format: int32 */
            gatewayId: null | number | string;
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
            package: null | components["schemas"]["JsonElement"];
            resolution?: components["schemas"]["ConflictResolution"];
            resolutions?: null | {
                [key: string]: components["schemas"]["ConflictResolution"];
            };
            baseSha?: null | string;
            previewToken?: null | string;
            reason?: null | string;
        };
        ProjectItem: {
            key?: string;
            areas?: string[];
            data?: components["schemas"]["JsonObject"];
        };
        ProjectLocalizationCatalogRequest: {
            package: null | components["schemas"]["JsonElement"];
        };
        ProjectLocalizationExportRequest: {
            locale: null | string;
            package: null | components["schemas"]["JsonElement"];
        };
        ProjectLocalizationImportItem: {
            textId: null | string;
            sourceText: null | string;
            translation: null | string;
        };
        ProjectLocalizationImportPreview: {
            /** Format: int32 */
            draftVersionId: null | number | string;
            locale: string;
            /** Format: int32 */
            totalRows: number | string;
            /** Format: int32 */
            catalogTotal: number | string;
            /** Format: int32 */
            missingFromImport: number | string;
            /** Format: int32 */
            validRows: number | string;
            /** Format: int32 */
            flaggedRows: number | string;
            /** Format: int32 */
            untranslated: number | string;
            /** Format: int32 */
            critical: number | string;
            /** Format: int32 */
            criticalUnreviewed: number | string;
            rows: components["schemas"]["ProjectLocalizationImportRow"][];
            errors: string[];
            ready: boolean;
        };
        ProjectLocalizationImportRequest: {
            locale: null | string;
            fileName: null | string;
            fileBase64: null | string;
            rows: null | components["schemas"]["ProjectLocalizationImportItem"][];
            note: null | string;
            package?: unknown;
        };
        ProjectLocalizationImportRow: {
            /** Format: int32 */
            rowNumber: number | string;
            textId: string;
            section: string;
            sectionLabel: string;
            objectKey: string;
            fieldPath: string;
            sourceText: string;
            translation: string;
            critical: boolean;
            translated: boolean;
            reviewed: boolean;
            status: string;
            flagged: boolean;
            issues: string[];
        };
        ProjectLocalizationPublishRequest: {
            reviewedTextIds: null | string[];
            note: null | string;
            package?: unknown;
        };
        ProjectLocalizationRuntimeEntry: {
            textId: string;
            section: string;
            sectionLabel: string;
            objectKey: string;
            fieldPath: string;
            sourceText: string;
            translation: null | string;
            effectiveText: string;
            fallbackToSource: boolean;
            critical: boolean;
        };
        ProjectLocalizationRuntimeRequest: {
            locale: null | string;
            package: null | components["schemas"]["JsonElement"];
        };
        ProjectLocalizationRuntimeView: {
            locale: string;
            /** Format: int32 */
            activeVersionId: null | number | string;
            /** Format: int32 */
            version: null | number | string;
            contentSha256: null | string;
            publishedBy: null | string;
            /** Format: int64 */
            publishedTs: null | number | string;
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            translated: number | string;
            /** Format: int32 */
            fallbackToSource: number | string;
            entries: components["schemas"]["ProjectLocalizationRuntimeEntry"][];
        };
        ProjectLocalizationVersionSummary: {
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            translated: number | string;
            /** Format: int32 */
            untranslated: number | string;
            /** Format: int32 */
            critical: number | string;
            /** Format: int32 */
            criticalUnreviewed: number | string;
            /** Format: int32 */
            flagged: number | string;
        };
        ProjectLocalizationVersionView: {
            /** Format: int32 */
            id: number | string;
            locale: string;
            /** Format: int32 */
            version: number | string;
            status: string;
            source: string;
            catalogSha256: string;
            contentSha256: string;
            summary: components["schemas"]["ProjectLocalizationVersionSummary"];
            note: string;
            createdBy: string;
            /** Format: int64 */
            createdTs: number | string;
            publishedBy: null | string;
            /** Format: int64 */
            publishedTs: null | number | string;
            reviewedTextIds: string[];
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
        ProjectPlan: {
            entries?: null | components["schemas"]["PlanEntry"][];
            warnings?: null | string[];
            effective?: null | components["schemas"]["PlanEntry"][];
        };
        ProjectPrecheck: {
            passed: boolean;
            summary: string;
            items: components["schemas"]["ProjectPrecheckItem"][];
            guarantees: components["schemas"]["ProjectPrecheckGuarantees"];
        };
        ProjectPrecheckGuarantees: {
            historyUntouched: boolean;
            productionDataUntouched: boolean;
            controlActionsExecuted: boolean;
            historyStatement: string;
            controlStatement: string;
            atomicPublishStatement: string;
        };
        ProjectPrecheckItem: {
            key: string;
            label: string;
            passed: boolean;
            blocking: boolean;
            detail: string;
        };
        ProjectPublishInfo: {
            stage: string;
            error: null | string;
            status?: null | components["schemas"]["ProjectPublishStatus"];
            errorCode?: null | string;
            correlationId?: null | string;
        };
        ProjectPublishStatus: {
            saved: boolean;
            /** Format: int32 */
            versionId: null | number | string;
            runtimeLoaded: boolean;
            runtimeError: null | string;
            gatewaysApplied: boolean;
            gateways: components["schemas"]["ProjectGatewayApplyStatus"][];
            state?: null | string;
            errorCode?: null | string;
            correlationId?: null | string;
        };
        ProjectRollbackRequest: {
            baseSha: null | string;
            previewToken?: null | string;
            reason?: null | string;
        };
        ProjectRollbackVerification: {
            /** Format: int32 */
            versionId: number | string;
            runtime: components["schemas"]["ProjectRuntimeSnapshotInfo"];
            devices: components["schemas"]["ProjectDeviceConnectionState"][];
            gateways: components["schemas"]["ProjectGatewayApplyStatus"][];
            gatewaysApplied: boolean;
            siteSettingsPreserved: boolean;
            localCredentialsPreserved: boolean;
            listenAddresses: string[];
        };
        ProjectRuntimeSnapshotInfo: {
            /** Format: int32 */
            version: number | string;
            /** Format: int32 */
            collectionVersion: number | string;
            /** Format: int64 */
            loadedAt: number | string;
            /** Format: int32 */
            deviceCount: number | string;
            /** Format: int32 */
            tagCount: number | string;
            /** Format: int32 */
            alarmRuleCount: number | string;
        };
        ProjectSnapshotRequest: {
            note: null | string;
            reason?: null | string;
        };
        ProjectSyncApplyReceiptRequest: {
            receiptId?: null | string;
            siteId?: null | string;
            /** Format: int32 */
            baselineVersion?: null | number | string;
            targetSha256?: null | string;
            success?: null | boolean;
            error?: null | string;
            appliedBy?: null | string;
            /** Format: int64 */
            appliedTs?: null | number | string;
        };
        ProjectSyncApplyResult: {
            receipt: components["schemas"]["ProjectSyncReceiptView"];
            site: null | components["schemas"]["ProjectSyncSiteView"];
            duplicate: boolean;
        };
        ProjectSyncBaselineDetail: {
            baseline: components["schemas"]["ProjectSyncBaselineView"];
            package: components["schemas"]["ProjectPackage"];
        };
        ProjectSyncBaselineRequest: {
            baselineKey: null | string;
            name: null | string;
            source: null | string;
            note: null | string;
            package?: unknown;
            packId?: null | string;
            parameters?: null | {
                [key: string]: string;
            };
        };
        ProjectSyncBaselineView: {
            /** Format: int32 */
            id: number | string;
            baselineKey: string;
            /** Format: int32 */
            version: number | string;
            name: string;
            source: string;
            contentSha256: string;
            summary: {
                [key: string]: number | string;
            };
            note: string;
            createdBy: string;
            /** Format: int64 */
            createdTs: number | string;
        };
        ProjectSyncChangeRow: {
            section: string;
            sectionLabel: string;
            objectKey: string;
            field: string;
            baseValue: string;
            masterValue: string;
            liveValue: string;
            resultValue: string;
            outcome: string;
            outcomeLabel: string;
            locked: boolean;
            conflict: boolean;
        };
        ProjectSyncDependency: {
            kind: string;
            target: string;
            requiredBy: string;
            satisfied: boolean;
            detail: string;
        };
        ProjectSyncEnabledRequest: {
            enabled: boolean;
        };
        ProjectSyncLocksRequest: {
            fields: null | string[];
        };
        ProjectSyncPlanView: {
            planId: string;
            siteId: string;
            /** Format: int32 */
            baselineId: number | string;
            /** Format: int32 */
            baselineVersion: number | string;
            baselineSha256: string;
            /** Format: int32 */
            previousBaselineId: null | number | string;
            /** Format: int32 */
            previousBaselineVersion: null | number | string;
            previousBaselineSha256: string;
            liveSha256: string;
            mergedSha256: string;
            rollbackSha256: string;
            rollbackSnapshotSha256: string;
            /** Format: int32 */
            rollbackBaselineId: null | number | string;
            /** Format: int32 */
            rollbackBaselineVersion: null | number | string;
            status: string;
            ready: boolean;
            errors: string[];
            warnings: string[];
            changes: components["schemas"]["ProjectSyncChangeRow"][];
            risks: components["schemas"]["ProjectSyncRisk"][];
            dependencies: components["schemas"]["ProjectSyncDependency"][];
            summary: components["schemas"]["ProjectSyncSummary"];
            createdBy: string;
            /** Format: int64 */
            createdTs: number | string;
            publishedBy: null | string;
            /** Format: int64 */
            publishedTs: null | number | string;
            receiptId: null | string;
            lockedFields: string[];
            appliedBy: null | string;
            /** Format: int64 */
            appliedTs: null | number | string;
        };
        ProjectSyncPreviewRequest: {
            siteId: null | string;
            /** Format: int32 */
            baselineId: null | number | string;
        };
        ProjectSyncPublishRequest: {
            note: null | string;
        };
        ProjectSyncPublishResult: {
            receipt: components["schemas"]["ProjectSyncReceiptView"];
            site: null | components["schemas"]["ProjectSyncSiteView"];
        };
        ProjectSyncReceiptView: {
            receiptId: string;
            planId: string;
            siteId: string;
            /** Format: int32 */
            baselineId: number | string;
            /** Format: int32 */
            baselineVersion: number | string;
            baselineSha256: string;
            targetSha256: string;
            snapshotSha256: string;
            /** Format: int32 */
            rollbackBaselineId: null | number | string;
            /** Format: int32 */
            rollbackBaselineVersion: null | number | string;
            rollbackSha256: string;
            status: string;
            error: null | string;
            baselineAdvanced: boolean;
            publishedBy: string;
            /** Format: int64 */
            publishedTs: number | string;
            appliedSha256: string;
            appliedBy: null | string;
            /** Format: int64 */
            appliedTs: null | number | string;
            /** Format: int32 */
            applyAttempts: number | string;
        };
        ProjectSyncRisk: {
            level: string;
            code: string;
            message: string;
        };
        ProjectSyncSiteRequest: {
            siteId: null | string;
            name: null | string;
            baselineKey: null | string;
            livePackage: null | components["schemas"]["JsonElement"];
            lockedFields?: null | string[];
            enabled?: null | boolean;
        };
        ProjectSyncSiteView: {
            /** Format: int32 */
            id: number | string;
            siteId: string;
            name: string;
            baselineKey: string;
            enabled: boolean;
            /** Format: int32 */
            appliedBaselineId: null | number | string;
            /** Format: int32 */
            appliedBaselineVersion: null | number | string;
            appliedBaselineSha256: string;
            liveSha256: string;
            lockedFields: string[];
            lastReceiptId: null | string;
            updatedBy: string;
            /** Format: int64 */
            updatedTs: number | string;
            publishState: string;
            pendingReceiptId: null | string;
            /** Format: int32 */
            pendingBaselineVersion: null | number | string;
            pendingTargetSha256: string;
        };
        ProjectSyncSnapshotRequest: {
            package: null | components["schemas"]["JsonElement"];
        };
        ProjectSyncSummary: {
            /** Format: int32 */
            totalRows: number | string;
            /** Format: int32 */
            masterUpdated: number | string;
            /** Format: int32 */
            added: number | string;
            /** Format: int32 */
            removed: number | string;
            /** Format: int32 */
            siteKept: number | string;
            /** Format: int32 */
            locked: number | string;
            /** Format: int32 */
            conflicts: number | string;
            /** Format: int32 */
            siteOnly: number | string;
        };
        ProjectTagReferenceLocation: {
            category: string;
            categoryLabel: string;
            /** Format: int32 */
            id: number | string;
            name: string;
            detail: null | string;
        };
        ProjectTextCatalogResult: {
            entries: components["schemas"]["ProjectTextEntry"][];
            summary: components["schemas"]["ProjectTextCatalogSummary"];
            catalogSha256: string;
        };
        ProjectTextCatalogSummary: {
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            sections: number | string;
            /** Format: int32 */
            critical: number | string;
            bySection: {
                [key: string]: number | string;
            };
        };
        ProjectTextEntry: {
            textId: string;
            section: string;
            sectionLabel: string;
            objectKey: string;
            fieldPath: string;
            sourceText: string;
            critical: boolean;
        };
        ProtocolCapability: {
            protocol: string;
            supported: boolean;
            reason: null | string;
        };
        ProtocolCapabilityItem: {
            protocol: string;
            configurable: boolean;
            driverInstalled: boolean;
            driverName: null | string;
            driverSource: null | string;
            driverVersion: null | string;
            onlineVerified: boolean;
            /** Format: int32 */
            deviceCount: number | string;
            /** Format: int32 */
            verifiedDeviceCount: number | string;
            /** Format: int64 */
            lastVerifiedTs: null | number | string;
            capabilities: components["schemas"]["DriverCapabilitiesDto"];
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
        RecipeBaseline: {
            /** Format: int32 */
            recipeCount: number | string;
            /** Format: int32 */
            publishedCount: number | string;
            digest: string;
            recipes: components["schemas"]["RecipeVersionRef"][];
            pendingDownloads: components["schemas"]["RecipeDownloadRef"][];
        };
        RecipeDownloadRef: {
            /** Format: int32 */
            id: number | string;
            recipeName: string;
            /** Format: int32 */
            version: number | string;
            /** Format: int32 */
            status: number | string;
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
        RecipeVersionRef: {
            /** Format: int32 */
            recipeId: number | string;
            name: string;
            /** Format: int32 */
            currentVersion: number | string;
            /** Format: int32 */
            publishedVersion: null | number | string;
        };
        RecomputeDifference: {
            scope: string;
            metric: string;
            key?: null | string;
            /** Format: double */
            before?: null | number | string;
            /** Format: double */
            after?: null | number | string;
            /** Format: double */
            delta?: null | number | string;
            /** Format: double */
            relativePercent?: null | number | string;
            beforeText?: null | string;
            afterText?: null | string;
            detail?: null | string;
        };
        RecomputeRunView: {
            /** Format: int64 */
            id: number | string;
            domain: string;
            scope: string;
            /** Format: int32 */
            areaId: null | number | string;
            /** Format: int64 */
            fromTs: number | string;
            /** Format: int64 */
            toTs: number | string;
            /** Format: int64 */
            baselineVersionId: null | number | string;
            /** Format: int32 */
            baselineVersion: null | number | string;
            /** Format: int64 */
            candidateVersionId: null | number | string;
            /** Format: int32 */
            candidateVersion: null | number | string;
            /** Format: int64 */
            calendarVersion: number | string;
            timeZoneId: string;
            inputDigest: string;
            beforeHash: string;
            afterHash: string;
            summary: string;
            status: string;
            createdBy: string;
            /** Format: int64 */
            createdTs: number | string;
            /** Format: int64 */
            durationMs: number | string;
            before: components["schemas"]["JsonElement"];
            after: components["schemas"]["JsonElement"];
            differences: components["schemas"]["RecomputeDifference"][];
        };
        ReplayCaptureRequest: {
            /** Format: int64 */
            fromTs: number | string;
            /** Format: int64 */
            toTs: number | string;
            /**
             * Format: int64
             * @default 0
             */
            timeShiftMs: number | string;
            sensitiveTerms?: null | string[];
        };
        ReplayRecorderStatusView: {
            /** Format: int64 */
            bufferedSamples: number | string;
            /** Format: int64 */
            evictedSamples: number | string;
            /** Format: int32 */
            maxSamples: number | string;
        };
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
        RetentionCleanupRequest: {
            previewId: null | string;
        };
        RotateKeyRequest: {
            /** Format: int32 */
            gracePeriodMinutes?: null | number | string;
        };
        RuleVersionPublishRequest: {
            note?: null | string;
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
            /** Format: uuid */
            commandId?: null | string;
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
            params?: null | {
                [key: string]: string;
            };
            /** Format: double */
            anchorX?: null | number | string;
            /** Format: double */
            anchorY?: null | number | string;
            scaleRule?: null | string;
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
            componentKey?: null | string;
            componentVersion?: null | string;
            componentBindings?: null | components["schemas"]["ScreenBinding"][];
            componentParams?: {
                [key: string]: boolean | number | string;
            };
            componentTheme?: null | string;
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
        SecretDiagnostic: {
            name: string;
            configured: boolean;
            source: string;
            protected: boolean;
            error: null | string;
        };
        SecurityCheck: {
            code: string;
            severity: string;
            passed: boolean;
            message: string;
            remediation?: null | string;
        };
        SecurityConfigurationReport: {
            environment: string;
            configurationLevel: string;
            /** Format: date-time */
            evaluatedAt: string;
            ready: boolean;
            /** Format: int32 */
            errorCount: number | string;
            /** Format: int32 */
            warningCount: number | string;
            transport: string;
            checks: components["schemas"]["SecurityCheck"][];
            secrets: components["schemas"]["SecretDiagnostic"][];
            services: components["schemas"]["ServiceExposure"][];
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
        ServiceExposure: {
            service: string;
            enabled: boolean;
            policy: string;
            binding: string;
        };
        SessionResponse: {
            token: string;
            /** Format: date-time */
            expiresAt: string;
            user: components["schemas"]["SessionUserView"];
            csrfToken?: null | string;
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
            /** Format: int64 */
            revision?: number | string;
            /** Format: int64 */
            version?: number | string;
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
            /** Format: int64 */
            revision?: null | number | string;
            /** Format: int64 */
            expectedRevision?: null | number | string;
            /** Format: int64 */
            version?: null | number | string;
            /** Format: int64 */
            expectedVersion?: null | number | string;
            /** Format: int64 */
            expectedUpdatedTs?: null | number | string;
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
            /** Format: int64 */
            revision?: null | number | string;
            /** Format: int64 */
            expectedRevision?: null | number | string;
            /** Format: int64 */
            version?: null | number | string;
            /** Format: int64 */
            expectedVersion?: null | number | string;
            /** Format: int64 */
            expectedUpdatedTs?: null | number | string;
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
        SpcRecomputeRequest: {
            /** Format: int32 */
            chartId: number | string;
            /** Format: int64 */
            from?: null | number | string;
            /** Format: int64 */
            to?: null | number | string;
            /** Format: int64 */
            baselineVersionId?: null | number | string;
            /** Format: int64 */
            candidateVersionId?: null | number | string;
        };
        /**
         * @default Timer
         * @enum {unknown}
         */
        SpcSamplingMode: "Timer" | "PerPiece" | "PerNewSample";
        StateMachineRejectReason: {
            code: string;
            message: string;
        };
        StationCycleSample: {
            stationId: string;
            /** Format: int64 */
            ts: number | string;
            /** Format: double */
            cycleMs: number | string;
            /** Format: double */
            machineMs?: null | number | string;
            /** Format: double */
            starvedMs?: null | number | string;
            /** Format: double */
            blockedMs?: null | number | string;
            /** Format: double */
            manualWaitMs?: null | number | string;
            /** Format: int32 */
            repeatActionCount?: null | number | string;
            /** Format: double */
            repeatActionMs?: null | number | string;
            source?: null | string;
            /** @default false */
            simulated: boolean;
            /** @default false */
            qualityInvalid: boolean;
            isUsable?: boolean;
            /** Format: double */
            passiveWaitMs?: null | number | string;
            /** Format: double */
            occupiedCycleMs?: null | number | string;
            /** Format: double */
            unattributedMs?: null | number | string;
        };
        StationCycleStats: {
            stationId: string;
            name: string;
            /** Format: int32 */
            sequence: number | string;
            /** Format: int32 */
            sampleCount: number | string;
            /** Format: double */
            standardCycleMs: number | string;
            /** Format: double */
            targetCycleMs: null | number | string;
            /** Format: double */
            meanCycleMs: number | string;
            /** Format: double */
            p50CycleMs: number | string;
            /** Format: double */
            p95CycleMs: number | string;
            /** Format: double */
            p99CycleMs: number | string;
            /** Format: double */
            minCycleMs: number | string;
            /** Format: double */
            maxCycleMs: number | string;
            /** Format: double */
            stdDevMs: number | string;
            /** Format: double */
            meanOccupiedCycleMs: number | string;
            /** Format: double */
            meanMachineMs: null | number | string;
            /** Format: double */
            meanStarvedMs: null | number | string;
            /** Format: double */
            meanBlockedMs: null | number | string;
            /** Format: double */
            meanManualWaitMs: null | number | string;
            /** Format: double */
            meanRepeatActionMs: null | number | string;
            /** Format: double */
            meanUnattributedMs: null | number | string;
            /** Format: double */
            repeatActionRate: null | number | string;
            /** Format: double */
            passiveWaitRatio: null | number | string;
            /** Format: double */
            manualWaitRatio: null | number | string;
            /** Format: double */
            utilization: number | string;
            /** Format: double */
            p95ExcessRatio: number | string;
            /** Format: double */
            occupiedTrendMsPer100: null | number | string;
            judgement: string;
            basis: string;
            dataGaps: string[];
            evidences: string[];
            /**
             * Format: int32
             * @default 0
             */
            duplicateSamples: number | string;
        };
        StationDefinition: {
            id: string;
            name: string;
            /** Format: int32 */
            sequence: number | string;
            /** Format: double */
            standardCycleMs: number | string;
            /** Format: int32 */
            deviceId?: null | number | string;
            /** Format: int32 */
            areaId?: null | number | string;
            /** Format: double */
            targetCycleMs?: null | number | string;
            /** @default true */
            enabled: boolean;
            /**
             * Format: int64
             * @default 1
             */
            revision: number | string;
            /** Format: int64 */
            updatedTs?: null | number | string;
        };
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
        TagDataType: "Bool" | "Int16" | "UInt16" | "Int32" | "UInt32" | "Float" | "Double" | "String";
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
        TakeoverIntegrityBaseline: {
            /** Format: int64 */
            capturedTs?: number | string;
            captureErrors?: null | {
                [key: string]: string;
            };
            config?: null | components["schemas"]["ConfigBaseline"];
            history?: null | components["schemas"]["HistoryBaseline"];
            alarms?: null | components["schemas"]["AlarmBaseline"];
            control?: null | components["schemas"]["ControlBaseline"];
            recipes?: null | components["schemas"]["RecipeBaseline"];
            batches?: null | components["schemas"]["BatchBaseline"];
            gateways?: null | components["schemas"]["GatewayBaseline"];
        };
        TakeoverIntegrityDiff: {
            key: string;
            module: string;
            title: string;
            detail: string;
            baseline: null | string;
            current: null | string;
            severity: string;
            /** @default true */
            needsReview: boolean;
        };
        TakeoverIntegrityFact: {
            key: string;
            label: string;
            baseline: null | string;
            current: null | string;
            status: string;
            detail?: null | string;
        };
        TakeoverIntegrityGap: {
            /** Format: int64 */
            from: null | number | string;
            /** Format: int64 */
            to: null | number | string;
            /** Format: int64 */
            lastHistorySyncTs: null | number | string;
            /** Format: int64 */
            lastRuntimeSyncTs: null | number | string;
            open: boolean;
            sources: string[];
        };
        TakeoverIntegrityModule: {
            module: string;
            status: string;
            summary: string;
            facts: components["schemas"]["TakeoverIntegrityFact"][];
        };
        TakeoverIntegrityReport: {
            takeoverId?: string;
            nodeId?: string;
            /** Format: int64 */
            takeoverTs?: number | string;
            /** Format: int64 */
            createdTs?: number | string;
            /** Format: int64 */
            startedTs?: null | number | string;
            /** Format: int64 */
            completedTs?: null | number | string;
            status?: string;
            error?: null | string;
            /** Format: int32 */
            runCount?: number | string;
            baseline?: null | components["schemas"]["TakeoverIntegrityBaseline"];
            gap?: null | components["schemas"]["TakeoverIntegrityGap"];
            modules?: components["schemas"]["TakeoverIntegrityModule"][];
            diffs?: components["schemas"]["TakeoverIntegrityDiff"][];
            reviews?: components["schemas"]["TakeoverIntegrityReview"][];
            summary?: null | string;
        };
        TakeoverIntegrityReview: {
            itemKey: string;
            result: string;
            note: string;
            reviewer: string;
            /** Format: int64 */
            ts: number | string;
        };
        TraceabilityAlarmView: {
            /** Format: int32 */
            id: number | string;
            /** Format: int64 */
            startTs: number | string;
            /** Format: int64 */
            endTs: null | number | string;
            /** Format: int32 */
            tagId: null | number | string;
            tagName: null | string;
            /** Format: int32 */
            deviceId: null | number | string;
            deviceName: null | string;
            message: string;
            level: string;
            category: string;
            consequence: string;
            state: string;
            /** Format: double */
            value: number | string;
            ackUser: null | string;
            /** Format: int64 */
            ackTs: null | number | string;
            acknowledged: boolean;
            firstOut: boolean;
            firstUp: boolean;
            simulated: boolean;
            /** Format: int64 */
            relatedRecordId: null | number | string;
            stationName: null | string;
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
        TraceabilityAttemptView: {
            /** Format: uuid */
            id: string;
            /** Format: int32 */
            jobId: number | string;
            jobName: string;
            /** Format: int32 */
            areaId: number | string;
            areaName: string;
            /** Format: int32 */
            deviceId: null | number | string;
            deviceName: null | string;
            sn: string;
            rawSn: string;
            cycleNo: string;
            kind: string;
            /** Format: int64 */
            retryOfRecordId: null | number | string;
            /** Format: int64 */
            recordId: null | number | string;
            /** Format: int32 */
            retryCount: number | string;
            reason: string;
            /** Format: int64 */
            startedTs: number | string;
            /** Format: int64 */
            closedTs: null | number | string;
            /** Format: int32 */
            reply: number | string;
            acknowledged: boolean;
            failureKind: string;
            error: null | string;
        };
        TraceabilityBatchView: {
            batchNumber: string;
            productName: string;
            unitName: string;
            /** Format: int32 */
            recipeId: number | string;
            recipeName: string;
            /** Format: int32 */
            recipeVersion: number | string;
            status: string;
            recipeEffective: boolean;
            /** Format: int64 */
            recipeEffectiveTs: null | number | string;
            /** Format: int64 */
            startedTs: number | string;
            /** Format: int64 */
            endedTs: null | number | string;
            startedBy: string;
            /** Format: int32 */
            recipeDownloadId: null | number | string;
            /** Format: int32 */
            goodCount: number | string;
            /** Format: int32 */
            scrapCount: number | string;
            /** Format: int32 */
            reworkCount: number | string;
            /** Format: int32 */
            pendingInspectionCount: number | string;
            quantityReconciled: boolean;
            message: null | string;
        };
        TraceabilityCurvePoint: {
            /** Format: int64 */
            ts: number | string;
            /** Format: double */
            value: number | string;
        };
        TraceabilityCurveView: {
            /** Format: int64 */
            recordId: number | string;
            stationName: string;
            /** Format: int64 */
            recordTs: number | string;
            name: string;
            /** Format: int32 */
            tagId: number | string;
            unit: null | string;
            /** Format: int64 */
            fromTs: number | string;
            /** Format: int64 */
            toTs: number | string;
            /** Format: double */
            capturedValue: number | string;
            /** Format: int64 */
            capturedTs: number | string;
            /** Format: double */
            min: number | string;
            /** Format: double */
            max: number | string;
            /** Format: double */
            avg: number | string;
            /** Format: int32 */
            pointCount: number | string;
            source: string;
            points: components["schemas"]["TraceabilityCurvePoint"][];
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
        TraceabilityDispositionEventView: {
            /** Format: int64 */
            id: number | string;
            /** Format: int64 */
            ts: number | string;
            user: string;
            action: string;
            fromStatus: string;
            toStatus: string;
            basis: string;
            note: string;
        };
        TraceabilityDispositionView: {
            /** Format: int32 */
            id: number | string;
            /** Format: int32 */
            inspectionId: number | string;
            /** Format: int32 */
            round: number | string;
            status: string;
            method: string;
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
            events: components["schemas"]["TraceabilityDispositionEventView"][];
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
        TraceabilityInspectionItemView: {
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
            instrument: string;
            /** Format: double */
            rawReading: null | number | string;
        };
        TraceabilityInspectionView: {
            /** Format: int32 */
            id: number | string;
            /** Format: int64 */
            ts: number | string;
            /** Format: int32 */
            areaId: number | string;
            areaName: string;
            result: string;
            rawResult: string;
            sn: string;
            batchNo: string;
            product: string;
            inspector: string;
            instrument: string;
            note: string;
            /** Format: int32 */
            defectCodeId: null | number | string;
            defectCode: null | string;
            defectName: null | string;
            defectCategory: null | string;
            /** Format: int32 */
            productId: null | number | string;
            /** Format: int32 */
            standardId: null | number | string;
            /** Format: int32 */
            standardVersion: null | number | string;
            standardName: null | string;
            /** Format: int32 */
            recheckOfId: null | number | string;
            /** Format: int32 */
            processUnitId: null | number | string;
            processUnitName: null | string;
            /** Format: int32 */
            deviceId: null | number | string;
            deviceName: null | string;
            /** Format: int32 */
            tagId: null | number | string;
            tagName: null | string;
            matchSource: string;
            /** Format: int32 */
            snBindingId: null | number | string;
            /** Format: int64 */
            version: number | string;
            /** Format: int64 */
            createdTs: number | string;
            /** Format: int64 */
            updatedTs: number | string;
            createdBy: string;
            updatedBy: string;
            amendmentReason: string;
            /** Format: int64 */
            deletedTs: null | number | string;
            deletedBy: null | string;
            deleteReason: null | string;
            items: components["schemas"]["TraceabilityInspectionItemView"][];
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
        TraceabilityLotAffectedProductsView: {
            lot: components["schemas"]["TraceabilityMaterialLotView"];
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            page: number | string;
            /** Format: int32 */
            pageSize: number | string;
            items: components["schemas"]["TraceabilityLotAffectedProductView"][];
        };
        TraceabilityLotAffectedProductView: {
            sn: string;
            productModel: string;
            productCode: string;
            batchNumber: string;
            /** Format: int32 */
            bindingCount: number | string;
            /** Format: int64 */
            firstBoundTs: number | string;
            /** Format: int64 */
            lastBoundTs: number | string;
            bindings: components["schemas"]["TraceabilityLotBindingSummaryView"][];
            stationNames: string[];
            /** Format: int32 */
            recordCount: number | string;
            /** Format: int32 */
            failedRecordCount: number | string;
            /** Format: int32 */
            inspectionCount: number | string;
            latestResult: string;
            hasReworkRetest: boolean;
            hasFailure: boolean;
        };
        TraceabilityLotBindingSummaryView: {
            /** Format: int64 */
            id: number | string;
            /** Format: int32 */
            areaId: number | string;
            areaName: string;
            /** Format: int32 */
            jobId: null | number | string;
            jobName: string;
            /** Format: double */
            quantity: null | number | string;
            unit: string;
            operator: string;
            /** Format: int64 */
            boundTs: number | string;
        };
        TraceabilityManualDecisionRequest: {
            note: null | string;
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
            /** @default false */
            requireApproval: boolean;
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
            /** @default Approved */
            status: string;
            /** @default false */
            requiresApproval: boolean;
            approvedBy?: null | string;
            /** Format: int64 */
            approvedTs?: null | number | string;
            approvalNote?: null | string;
        };
        TraceabilityManualRecordView: {
            /** Format: int64 */
            id: number | string;
            /** Format: int64 */
            originalRecordId: null | number | string;
            /** Format: int32 */
            jobId: number | string;
            jobName: string;
            /** Format: int32 */
            areaId: number | string;
            areaName: string;
            sn: string;
            cycleNo: null | string;
            /** Format: int64 */
            ts: number | string;
            outcome: string;
            source: string;
            reason: string;
            operator: string;
            parameters: components["schemas"]["TraceabilityParameterView"][];
        };
        TraceabilityMaterialBindingView: {
            /** Format: int64 */
            id: number | string;
            /** Format: int32 */
            lotId: number | string;
            lotNo: string;
            materialCode: string;
            materialName: string;
            supplier: string;
            sn: string;
            /** Format: int32 */
            areaId: number | string;
            areaName: string;
            /** Format: int32 */
            jobId: null | number | string;
            jobName: string;
            /** Format: double */
            quantity: null | number | string;
            unit: string;
            operator: string;
            source: string;
            note: string;
            /** Format: int64 */
            boundTs: number | string;
            createdBy: string;
            /** Format: int64 */
            createdTs: number | string;
        };
        TraceabilityMaterialLotBindRequest: {
            lotNo: string;
            sn: string;
            /** Format: int32 */
            areaId?: null | number | string;
            materialCode?: null | string;
            materialName?: null | string;
            supplier?: null | string;
            /** Format: int32 */
            jobId?: null | number | string;
            stationName?: null | string;
            /** Format: double */
            quantity?: null | number | string;
            unit?: null | string;
            note?: null | string;
            /** Format: int64 */
            boundTs?: null | number | string;
        };
        TraceabilityMaterialLotPage: {
            items: components["schemas"]["TraceabilityMaterialLotView"][];
            /** Format: int32 */
            total: number | string;
            /** Format: int32 */
            page: number | string;
            /** Format: int32 */
            pageSize: number | string;
        };
        TraceabilityMaterialLotView: {
            /** Format: int32 */
            id: number | string;
            /** Format: int32 */
            areaId: number | string;
            areaName: string;
            lotNo: string;
            materialCode: string;
            materialName: string;
            supplier: string;
            createdBy: string;
            /** Format: int64 */
            createdTs: number | string;
            /** Format: int64 */
            updatedTs: number | string;
            /** Format: int32 */
            bindingCount: number | string;
            /** Format: int32 */
            affectedProductCount: number | string;
            /** Format: int64 */
            lastBoundTs: null | number | string;
        };
        TraceabilityOperatorView: {
            name: string;
            roles: string[];
            sources: string[];
            /** Format: int32 */
            eventCount: number | string;
            /** Format: int64 */
            firstTs: null | number | string;
            /** Format: int64 */
            lastTs: null | number | string;
        };
        /** @enum {unknown} */
        TraceabilityOutcome: "NotEvaluated" | "Passed" | "Failed" | "Unknown";
        TraceabilityOutcomeMapping: {
            /** Format: double */
            passValue: number | string;
            /** Format: double */
            failValue: number | string;
        };
        TraceabilityOverviewSummaryView: {
            finalResult: string;
            /** Format: int32 */
            stationCount: number | string;
            /** Format: int32 */
            recordCount: number | string;
            /** Format: int32 */
            passedRecordCount: number | string;
            /** Format: int32 */
            failedRecordCount: number | string;
            /** Format: int32 */
            reworkCount: number | string;
            /** Format: int32 */
            retestCount: number | string;
            /** Format: int32 */
            materialLotCount: number | string;
            /** Format: int32 */
            inspectionCount: number | string;
            /** Format: int32 */
            recheckCount: number | string;
            /** Format: int32 */
            alarmCount: number | string;
            /** Format: int32 */
            operatorCount: number | string;
            /** Format: int32 */
            curveCount: number | string;
            /** Format: int64 */
            firstTs: null | number | string;
            /** Format: int64 */
            lastTs: null | number | string;
            hasRework: boolean;
            hasRetest: boolean;
        };
        TraceabilityParameterView: {
            name: string;
            /** Format: int32 */
            tagId: number | string;
            /** Format: double */
            value: number | string;
            unit: null | string;
            outcome: null | string;
            /** Format: int64 */
            ts: null | number | string;
            quality: null | string;
            simulated: boolean;
            /** Format: int64 */
            sourceTs: null | number | string;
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
        TraceabilityProductIdentityView: {
            sn: string;
            productModel: string;
            productCode: string;
            /** Format: int32 */
            productId: null | number | string;
            snSource: string;
            bindingBatchNo: string;
            batchStatus: string;
        };
        TraceabilityProductOverview: {
            sn: string;
            found: boolean;
            product: components["schemas"]["TraceabilityProductIdentityView"];
            batch: null | components["schemas"]["TraceabilityBatchView"];
            summary: components["schemas"]["TraceabilityOverviewSummaryView"];
            materialLots: components["schemas"]["TraceabilityMaterialBindingView"][];
            stations: components["schemas"]["TraceabilityStationRecordView"][];
            stationSummaries: components["schemas"]["TraceabilityStationSummaryView"][];
            attempts: components["schemas"]["TraceabilityAttemptView"][];
            inspections: components["schemas"]["TraceabilityInspectionView"][];
            visionResults: components["schemas"]["TraceabilityVisionResultView"][];
            testData: components["schemas"]["TraceabilityTestDataView"][];
            operators: components["schemas"]["TraceabilityOperatorView"][];
            recipes: components["schemas"]["TraceabilityRecipeView"][];
            alarms: components["schemas"]["TraceabilityAlarmView"][];
            reworkRetests: components["schemas"]["TraceabilityReworkRetestView"][];
            manualRecords: components["schemas"]["TraceabilityManualRecordView"][];
            dispositions: components["schemas"]["TraceabilityDispositionView"][];
        };
        TraceabilityRecipeView: {
            /** Format: int32 */
            downloadId: null | number | string;
            /** Format: int32 */
            recipeId: number | string;
            recipeName: string;
            /** Format: int32 */
            version: number | string;
            status: string;
            requestedBy: string;
            approvedBy: null | string;
            /** Format: int64 */
            createdTs: null | number | string;
            /** Format: int64 */
            startedTs: null | number | string;
            /** Format: int64 */
            endedTs: null | number | string;
            /** Format: int32 */
            written: number | string;
            message: string;
            source: string;
        };
        TraceabilityRecomputeRequest: {
            /** Format: int32 */
            jobId: number | string;
            /** Format: int64 */
            from?: null | number | string;
            /** Format: int64 */
            to?: null | number | string;
            /** Format: int64 */
            baselineVersionId?: null | number | string;
            /** Format: int64 */
            candidateVersionId?: null | number | string;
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
            /** @default  */
            ruleSnapshotHash: string;
        };
        TraceabilityReworkRetestView: {
            type: string;
            source: string;
            /** Format: int64 */
            id: number | string;
            /** Format: int64 */
            ts: number | string;
            stationName: string;
            result: string;
            /** Format: int64 */
            originalRecordId: null | number | string;
            originalResult: null | string;
            originalStationName: null | string;
            cycleNo: string;
            /** Format: int32 */
            round: number | string;
            operator: null | string;
            note: null | string;
        };
        /** @enum {unknown} */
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
        TraceabilityStationRecordView: {
            /** Format: int64 */
            id: number | string;
            /** Format: int32 */
            jobId: number | string;
            stationName: string;
            /** Format: int32 */
            areaId: number | string;
            areaName: string;
            /** Format: int64 */
            ts: number | string;
            /** Format: int64 */
            sampledTs: null | number | string;
            outcome: string;
            runKind: string;
            cycleNo: string;
            /** Format: int64 */
            jobRevision: number | string;
            acknowledged: boolean;
            simulated: boolean;
            /** Format: int64 */
            originalRecordId: null | number | string;
            originalStationName: null | string;
            originalOutcome: null | string;
            /** Format: int32 */
            round: null | number | string;
            operator: null | string;
            deviceName: null | string;
            parameters: components["schemas"]["TraceabilityParameterView"][];
        };
        TraceabilityStationSummaryView: {
            /** Format: int32 */
            jobId: number | string;
            stationName: string;
            /** Format: int32 */
            visits: number | string;
            /** Format: int32 */
            passed: number | string;
            /** Format: int32 */
            failed: number | string;
            /** Format: int64 */
            firstTs: number | string;
            /** Format: int64 */
            lastTs: number | string;
            latestOutcome: string;
            runKinds: string[];
        };
        /** @enum {unknown} */
        TraceabilityTcpMode: "Client" | "Server";
        TraceabilityTestDataView: {
            /** Format: int64 */
            recordId: number | string;
            /** Format: int32 */
            jobId: number | string;
            stationName: string;
            /** Format: int64 */
            ts: number | string;
            outcome: string;
            parameters: components["schemas"]["TraceabilityParameterView"][];
            curves: components["schemas"]["TraceabilityCurveView"][];
        };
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
        TraceabilityVisionResultView: {
            source: string;
            /** Format: int64 */
            sourceId: number | string;
            /** Format: int64 */
            ts: number | string;
            stationName: string;
            deviceName: null | string;
            result: string;
            inspector: null | string;
            instrument: null | string;
            note: null | string;
            parameters: components["schemas"]["TraceabilityParameterView"][];
            items: components["schemas"]["TraceabilityInspectionItemView"][];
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
        WaitAttribution: {
            stationId: string;
            stationName: string;
            /** Format: int32 */
            sequence: number | string;
            /** Format: double */
            meanWaitMs: number | string;
            /** Format: double */
            shareOfTotalWait: number | string;
            /** Format: double */
            shareOfStationCycle: number | string;
            likelyConstraintStationId: string;
            likelyConstraintStationName: string;
            basis: string;
            evidence: string;
        };
        WorkerHealthEntry: {
            name: string;
            tier: components["schemas"]["WorkerTier"];
            status: components["schemas"]["WorkerHealthStatus"];
            /** Format: int32 */
            failureCount: number | string;
            /** Format: int32 */
            consecutiveFailures: number | string;
            /** Format: int32 */
            retryLimit: number | string;
            /** Format: int32 */
            queueCapacity: number | string;
            /** Format: int32 */
            queueDepth: number | string;
            /** Format: int64 */
            lastSuccessTs: number | string;
            /** Format: int64 */
            lastFailureTs: number | string;
            lastError: null | string;
        };
        WorkerHealthSnapshot: {
            /** Format: int64 */
            generatedTs: number | string;
            coreReady: boolean;
            failedCoreWorkers: string[];
            workers: components["schemas"]["WorkerHealthEntry"][];
        };
        /** @enum {unknown} */
        WorkerHealthStatus: "Healthy" | "Degraded" | "CircuitOpen" | "Stopped";
        /** @enum {unknown} */
        WorkerTier: "CoreSafety" | "CoreData" | "NonCore";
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
            /** Format: int64 */
            revision?: null | number | string;
            /** Format: int64 */
            expectedRevision?: null | number | string;
            /** Format: int64 */
            version?: null | number | string;
            /** Format: int64 */
            expectedVersion?: null | number | string;
            /** Format: int64 */
            expectedUpdatedTs?: null | number | string;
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
            /** Format: int64 */
            revision?: null | number | string;
            /** Format: int64 */
            expectedRevision?: null | number | string;
            /** Format: int64 */
            version?: null | number | string;
            /** Format: int64 */
            expectedVersion?: null | number | string;
            /** Format: int64 */
            expectedUpdatedTs?: null | number | string;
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
            /** Format: int64 */
            revision?: null | number | string;
            /** Format: int64 */
            expectedRevision?: null | number | string;
            /** Format: int64 */
            version?: null | number | string;
            /** Format: int64 */
            expectedVersion?: null | number | string;
            /** Format: int64 */
            expectedUpdatedTs?: null | number | string;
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

export type webhooks = Record<string, never>;

export type $defs = Record<string, never>;
