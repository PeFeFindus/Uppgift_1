
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace CookieClickerBot;

public sealed class CookieClickerAutomation
{
    private static readonly HttpClient Http = new();
    private static readonly TimeSpan EvaluationDelay = TimeSpan.FromMilliseconds(1);
    private const int MaxClicksPerEvaluation = 1000;
    private sealed record PurchaseCandidate(
        string Name,
        string Kind,
        double Cost,
        double AddedCps,
        double PaybackSeconds,
        bool Affordable
    );

    public event Action<string>? StatusChanged;
    public event Action<int, string>? CookieDetected;
    public event Action<int>? ClicksPerformed;
    public event Action<int>? WrinklerDetected;
    public event Action<int, double>? WrinklersPopped;
    public event Action<string>? PurchaseRecommendationChanged;
    public event Action<string>? WrinklerCountdownChanged;
    public event Action<IReadOnlyList<ImageMatch>>? ImageMatchesDetected;

    public async Task RunAsync(
        BotSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.WrinklerPop is null)
        {
            throw new ArgumentException("Wrinkler pop settings are required.", nameof(settings));
        }

        int clicksPerBatch = settings.ClicksPerBatch;
        WrinklerPopSettings wrinklerPopSettings = settings.WrinklerPop;
        if (clicksPerBatch is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(clicksPerBatch),
                "Clicks per batch must be between 1 and 1,000."
            );
        }

        if (!Enum.IsDefined(wrinklerPopSettings.Mode))
        {
            throw new ArgumentOutOfRangeException(nameof(wrinklerPopSettings));
        }
        if (wrinklerPopSettings.Mode == WrinklerPopMode.AfterMinutes &&
            wrinklerPopSettings.Minutes is not (1 or 5 or 10 or 15 or 30))
        {
            throw new ArgumentOutOfRangeException(
                nameof(wrinklerPopSettings),
                "Wrinkler timer must be 1, 5, 10, 15, or 30 minutes."
            );
        }

        if (settings.ImageDiagnosticsEnabled &&
            string.IsNullOrWhiteSpace(settings.ImageTemplatePath))
        {
            throw new ArgumentException(
                "Choose a template image before enabling image diagnostics.",
                nameof(settings)
            );
        }

        if (settings.ImageDiagnosticsEnabled &&
            (!double.IsFinite(settings.ImageMatchThreshold) ||
             settings.ImageMatchThreshold is < 0 or > 1))
        {
            throw new ArgumentOutOfRangeException(
                nameof(settings),
                "Image match threshold must be between 0 and 1."
            );
        }

        if (settings.ImageDiagnosticsEnabled &&
            settings.ImageCaptureIntervalSeconds is < 1 or > 60)
        {
            throw new ArgumentOutOfRangeException(
                nameof(settings),
                "Image capture interval must be between 1 and 60 seconds."
            );
        }

        if (settings.ImageDiagnosticsEnabled &&
            !File.Exists(settings.ImageTemplatePath))
        {
            throw new FileNotFoundException(
                "Golden-cookie template image was not found.",
                settings.ImageTemplatePath
            );
        }

        StatusChanged?.Invoke("Searching for Cookie Clicker...");

        string json = await Http.GetStringAsync(
            "http://127.0.0.1:9222/json",
            cancellationToken
        );

        using JsonDocument document = JsonDocument.Parse(json);

        var target = document.RootElement
            .EnumerateArray()
            .FirstOrDefault(page =>
                page.GetProperty("type").GetString() == "page" &&
                page.GetProperty("url").GetString()!
                    .Contains("orteil.dashnet.org/cookieclicker")
            );

        if (target.ValueKind == JsonValueKind.Undefined)
        {
            throw new InvalidOperationException(
                "Cookie Clicker tab not found. Open it in Opera and start Opera with remote debugging on port 9222."
            );
        }

        string wsUrl = target
            .GetProperty("webSocketDebuggerUrl")
            .GetString()!;

        StatusChanged?.Invoke("Cookie Clicker found!");

        using ClientWebSocket socket = new();

        await socket.ConnectAsync(
            new Uri(wsUrl),
            cancellationToken
        );

        StatusChanged?.Invoke("Connected. Monitoring Golden Cookies and Wrinklers...");

        int commandId = 0;
        int clicksRemainingInBatch = clicksPerBatch;
        HashSet<int> detectedCookies = new();
        HashSet<int> activeWrinklers = new();
        Dictionary<int, DateTime> wrinklerAttachedAt = new();
        bool recommendationScanActive = true;
        int recommendationIndex = 0;
        int recommendationCandidateCount = -1;
        PurchaseCandidate? bestRecommendation = null;
        DateTime nextRecommendationCandidateAt = DateTime.MinValue;
        DateTime nextRecommendationScanAt = DateTime.MinValue;
        DateTime nextCountdownUpdate = DateTime.MinValue;
        string? lastRecommendation = null;
        double? recommendedPurchaseCost = null;
        string? lastWrinklerCountdown = null;
        Queue<(DateTime Timestamp, double Gap)> thresholdSamples = new();
        using CookieDetector? imageDetector = settings.ImageDiagnosticsEnabled
            ? new CookieDetector(settings)
            : null;
        DateTime nextImageCaptureAt = DateTime.MinValue;

        while (socket.State == WebSocketState.Open &&
               !cancellationToken.IsCancellationRequested)
        {
            DateTime now = DateTime.UtcNow;
            if (imageDetector is not null && now >= nextImageCaptureAt)
            {
                nextImageCaptureAt = now.AddSeconds(settings.ImageCaptureIntervalSeconds);
                commandId++;
                byte[] screenshot = await CaptureScreenshotAsync(
                    socket,
                    commandId,
                    cancellationToken
                );
                IReadOnlyList<ImageMatch> matches = await Task.Run(
                    () => imageDetector.Detect(screenshot),
                    cancellationToken
                );
                ImageMatchesDetected?.Invoke(matches);
            }

            if (!recommendationScanActive && now >= nextRecommendationScanAt)
            {
                recommendationScanActive = true;
                recommendationIndex = 0;
                recommendationCandidateCount = -1;
                bestRecommendation = null;
                nextRecommendationCandidateAt = now;
            }
            bool evaluateRecommendationCandidate = recommendationScanActive &&
                now >= nextRecommendationCandidateAt;
            if (evaluateRecommendationCandidate)
            {
                nextRecommendationCandidateAt = now.AddMilliseconds(25);
            }

            bool updateCountdown = now >= nextCountdownUpdate;
            if (updateCountdown)
            {
                nextCountdownUpdate = now.AddMilliseconds(250);
            }

            int clicksToAttempt = Math.Min(clicksRemainingInBatch, MaxClicksPerEvaluation);
            int? recommendationIndexToEvaluate = evaluateRecommendationCandidate
                ? recommendationIndex
                : null;
            string expression = CreateEvaluationExpression(
                clicksToAttempt,
                recommendationIndexToEvaluate
            );

            commandId++;
            string response = await EvaluateAsync(
                socket,
                commandId,
                expression,
                cancellationToken
            );

            using JsonDocument result = JsonDocument.Parse(response);
            JsonElement cookies = GetEvaluationValue(result.RootElement);
            BrowserDetectionResult detection = CookieDetector.ParseBrowserState(cookies);

            int clicksPerformed = detection.ClicksPerformed;
            if (clicksPerformed > 0)
            {
                ClicksPerformed?.Invoke(clicksPerformed);
                clicksRemainingInBatch -= clicksPerformed;
                if (clicksRemainingInBatch <= 0)
                {
                    clicksRemainingInBatch = clicksPerBatch;
                }
            }

            foreach (BrowserCookie cookie in detection.Cookies)
            {
                if (detectedCookies.Add(cookie.Id))
                {
                    CookieDetected?.Invoke(cookie.Id, cookie.Type);
                }
            }

            double cookieBank = detection.CookieBank;
            double wrinklerPayout = detection.WrinklerPayout;
            Dictionary<int, double> wrinklerPayouts = detection.Wrinklers
                .ToDictionary(wrinkler => wrinkler.Id, wrinkler => wrinkler.Payout);

            bool wrinklerSetChanged = !activeWrinklers.SetEquals(wrinklerPayouts.Keys);
            foreach (int id in wrinklerPayouts.Keys)
            {
                if (activeWrinklers.Add(id))
                {
                    wrinklerAttachedAt[id] = now;
                    WrinklerDetected?.Invoke(id);
                }
            }
            foreach (int id in activeWrinklers.Where(id => !wrinklerPayouts.ContainsKey(id)).ToArray())
            {
                activeWrinklers.Remove(id);
                wrinklerAttachedAt.Remove(id);
            }

            bool recommendationScanCompleted = false;
            if (evaluateRecommendationCandidate)
            {
                int candidateCount = GetRequiredProperty(
                    cookies,
                    "recommendationCandidateCount",
                    "bot result"
                ).GetInt32();
                bool candidateEvaluated = GetRequiredProperty(
                    cookies,
                    "recommendationCandidateEvaluated",
                    "bot result"
                ).GetBoolean();
                if (candidateCount < 0)
                {
                    throw new InvalidOperationException(
                        "Cookie Clicker returned an invalid purchase candidate count."
                    );
                }

                bool discardCandidate = false;
                if (candidateCount != recommendationCandidateCount)
                {
                    recommendationCandidateCount = candidateCount;
                    bestRecommendation = null;
                    if (recommendationIndex != 0)
                    {
                        recommendationIndex = 0;
                        discardCandidate = true;
                    }
                }

                if (candidateCount == 0)
                {
                    recommendationScanCompleted = true;
                }
                else if (!discardCandidate &&
                         candidateEvaluated &&
                         recommendationIndex < candidateCount)
                {
                    JsonElement candidateData = GetRequiredProperty(
                        cookies,
                        "recommendationCandidate",
                        "bot result"
                    );
                    if (candidateData.ValueKind == JsonValueKind.Object)
                    {
                        PurchaseCandidate candidate = new(
                            GetRequiredProperty(candidateData, "name", "purchase candidate")
                                .GetString() ?? "Unknown item",
                            GetRequiredProperty(candidateData, "kind", "purchase candidate")
                                .GetString() ?? "Item",
                            GetRequiredProperty(candidateData, "cost", "purchase candidate")
                                .GetDouble(),
                            GetRequiredProperty(candidateData, "addedCps", "purchase candidate")
                                .GetDouble(),
                            GetRequiredProperty(
                                candidateData,
                                "paybackSeconds",
                                "purchase candidate"
                            ).GetDouble(),
                            GetRequiredProperty(candidateData, "affordable", "purchase candidate")
                                .GetBoolean()
                        );

                        if (bestRecommendation is null ||
                            IsBetterCandidate(candidate, bestRecommendation))
                        {
                            bestRecommendation = candidate;
                        }
                    }

                    recommendationIndex++;
                    recommendationScanCompleted = recommendationIndex >= candidateCount;
                }

                if (recommendationScanCompleted)
                {
                    recommendationScanActive = false;
                    nextRecommendationScanAt = DateTime.UtcNow.AddSeconds(1);
                    double? previousPurchaseCost = recommendedPurchaseCost;
                    recommendedPurchaseCost = bestRecommendation?.Cost;

                    if (recommendedPurchaseCost != previousPurchaseCost)
                    {
                        thresholdSamples.Clear();
                    }

                    string recommendation = FormatRecommendation(bestRecommendation);
                    if (!string.Equals(
                        recommendation,
                        lastRecommendation,
                        StringComparison.Ordinal
                    ))
                    {
                        lastRecommendation = recommendation;
                        PurchaseRecommendationChanged?.Invoke(recommendation);
                    }
                }
            }

            List<int> wrinklersToPop = SelectWrinklersToPop(
                wrinklerPopSettings,
                cookieBank,
                recommendedPurchaseCost,
                wrinklerPayouts,
                wrinklerAttachedAt,
                now
            );
            int wrinklersPopped = 0;
            double poppedPayout = 0;
            if (wrinklersToPop.Count > 0)
            {
                commandId++;
                string popResponse = await EvaluateAsync(
                    socket,
                    commandId,
                    CreatePopExpression(wrinklersToPop),
                    cancellationToken
                );
                using JsonDocument popResult = JsonDocument.Parse(popResponse);
                JsonElement popData = GetEvaluationValue(popResult.RootElement);
                wrinklersPopped = GetRequiredProperty(popData, "count", "wrinkler pop result")
                    .GetInt32();
                poppedPayout = GetRequiredProperty(popData, "payout", "wrinkler pop result")
                    .GetDouble();

                foreach (JsonElement idElement in GetRequiredProperty(
                    popData,
                    "ids",
                    "wrinkler pop result"
                ).EnumerateArray())
                {
                    int id = idElement.GetInt32();
                    activeWrinklers.Remove(id);
                    wrinklerAttachedAt.Remove(id);
                }

                if (wrinklersPopped > 0)
                {
                    WrinklersPopped?.Invoke(wrinklersPopped, poppedPayout);
                }
            }

            if (updateCountdown)
            {
                string countdown = GetWrinklerCountdown(
                    wrinklerPopSettings,
                    now,
                    cookieBank,
                    wrinklerPayout,
                    recommendedPurchaseCost,
                    wrinklerPayouts,
                    wrinklerAttachedAt,
                    wrinklersPopped,
                    wrinklerSetChanged,
                    thresholdSamples
                );

                if (!string.Equals(countdown, lastWrinklerCountdown, StringComparison.Ordinal))
                {
                    lastWrinklerCountdown = countdown;
                    WrinklerCountdownChanged?.Invoke(countdown);
                }
            }

            await Task.Delay(EvaluationDelay, cancellationToken);

        }

        StatusChanged?.Invoke("Bot stopped.");

        if (socket.State == WebSocketState.Open)
        {
            await socket.CloseAsync(
                WebSocketCloseStatus.NormalClosure,
                "Bot stopped",
                cancellationToken
            );
        }
    }

    private static string CreateEvaluationExpression(
        int clicksPerBatch,
        int? recommendationIndex)
    {
        string candidateIndex = recommendationIndex?.ToString(
            System.Globalization.CultureInfo.InvariantCulture
        ) ?? "null";
        return $$"""
            (() => {
                const wrinklers = Game.wrinklers
                    .filter(wrinkler => wrinkler.phase === 2);
                const estimatePayout = wrinkler => {
                    let multiplier = 1.1;
                    if (Game.Has("Sacrilegious corruption")) multiplier *= 1.05;
                    multiplier *= 1 + Game.auraMult("Dragon Guts") * 0.2;
                    if (wrinkler.type === 1) multiplier *= 3;
                    if (Game.Has("Wrinklerspawn")) multiplier *= 1.05;
                    if (Game.hasGod) {
                        const scorn = Game.hasGod("scorn");
                        if (scorn === 1) multiplier *= 1.15;
                        else if (scorn === 2) multiplier *= 1.1;
                        else if (scorn === 3) multiplier *= 1.05;
                    }
                    return wrinkler.sucked * multiplier;
                };
                const wrinklerData = wrinklers.map(w => ({
                    id: w.id,
                    payout: estimatePayout(w)
                }));
                const wrinklerPayout = wrinklerData.reduce(
                    (total, wrinkler) => total + wrinkler.payout,
                    0
                );
                const cookieBank = Game.cookies;

                const clickableShimmers = Game.shimmers.filter(
                    s => s.type === "golden" || s.type === "reindeer"
                );

                const cookieData = clickableShimmers.map(s => ({
                    id: s.id,
                    type: s.type === "reindeer"
                        ? "Reindeer"
                        : (s.wrath ? "Wrath cookie" : "Golden cookie")
                }));

                let clicks = 0;
                const hasClickableShimmer = clickableShimmers.length > 0;
                if (hasClickableShimmer) {
                    for (const shimmer of clickableShimmers) {
                        shimmer.pop();
                    }
                } else {
                    clicks = {{clicksPerBatch}};
                    for (let i = 0; i < clicks; i++) {
                        Game.ClickCookie();
                    }
                }

                let recommendationCandidateCount = -1;
                let recommendationCandidateEvaluated = false;
                let recommendationCandidate = null;
                const candidateIndex = {{candidateIndex}};
                if (candidateIndex !== null) {
                    const candidates = [];
                    for (const building of Game.ObjectsById) {
                        if (building.locked) {
                            continue;
                        }
                        candidates.push({
                            item: building,
                            kind: "Building",
                            cost: building.getPrice(),
                            isBuilding: true
                        });
                    }

                    for (const upgrade of Game.UpgradesInStore) {
                        if (upgrade.bought) {
                            continue;
                        }

                        const cost = typeof upgrade.getPrice === "function"
                            ? upgrade.getPrice()
                            : upgrade.basePrice;
                        candidates.push({
                            item: upgrade,
                            kind: "Upgrade",
                            cost,
                            isBuilding: false
                        });
                    }

                    recommendationCandidateCount = candidates.length;
                    const candidate = candidates[candidateIndex];
                    if (candidate && !hasClickableShimmer) {
                        const currentCps = Game.cookiesPs;
                        const originalWin = Game.Win;
                        const highestRawCps = Game.cookiesPsRawHighest;
                        const originalAmount = candidate.isBuilding
                            ? candidate.item.amount
                            : null;
                        const originalBought = candidate.isBuilding
                            ? null
                            : candidate.item.bought;
                        let addedCps = 0;

                        try {
                            Game.Win = function() {};
                            if (candidate.isBuilding) {
                                candidate.item.amount = originalAmount + 1;
                            } else {
                                candidate.item.bought = 1;
                            }
                            Game.CalculateGains();
                            addedCps = Game.cookiesPs - currentCps;
                        } finally {
                            if (candidate.isBuilding) {
                                candidate.item.amount = originalAmount;
                            } else {
                                candidate.item.bought = originalBought;
                            }
                            try {
                                Game.CalculateGains();
                            } finally {
                                Game.Win = originalWin;
                                Game.cookiesPsRawHighest = highestRawCps;
                            }
                        }

                        const paybackSeconds = candidate.cost / addedCps;
                        if (Number.isFinite(candidate.cost) &&
                            candidate.cost >= 0 &&
                            Number.isFinite(addedCps) &&
                            addedCps > 0 &&
                            Number.isFinite(paybackSeconds)) {
                            recommendationCandidate = {
                                name: candidate.item.name,
                                kind: candidate.kind,
                                cost: candidate.cost,
                                addedCps,
                                paybackSeconds,
                                affordable: Game.cookies >= candidate.cost
                            };
                        }
                        recommendationCandidateEvaluated = true;
                    }
                }

                return {
                    clicks,
                    cookies: cookieData,
                    cookieBank,
                    wrinklers: wrinklerData,
                    wrinklerPayout,
                    recommendationCandidateCount,
                    recommendationCandidateEvaluated,
                    recommendationCandidate
                };
            })()
            """;
    }

    private static bool IsBetterCandidate(
        PurchaseCandidate candidate,
        PurchaseCandidate current)
    {
        if (candidate.Affordable != current.Affordable)
        {
            return candidate.Affordable;
        }

        if (Math.Abs(candidate.PaybackSeconds - current.PaybackSeconds) > 0.000001)
        {
            return candidate.PaybackSeconds < current.PaybackSeconds;
        }

        if (Math.Abs(candidate.AddedCps - current.AddedCps) > 0.000001)
        {
            return candidate.AddedCps > current.AddedCps;
        }

        return candidate.Cost < current.Cost;
    }

    private static string FormatRecommendation(PurchaseCandidate? recommendation)
    {
        if (recommendation is null)
        {
            return "No available purchase has a positive CPS return.";
        }

        return $"{recommendation.Name} ({recommendation.Kind}) | " +
            $"Cost {CookieNumberFormatter.Format(recommendation.Cost)} | " +
            $"+{CookieNumberFormatter.Format(recommendation.AddedCps, 2)} CPS | " +
            $"Payback {FormatDuration(recommendation.PaybackSeconds)} | " +
            (recommendation.Affordable ? "Affordable" : "Save first");
    }

    private static string FormatDuration(double seconds)
    {
        if (seconds < 60)
        {
            return $"{seconds:N1}s";
        }
        if (seconds < 3600)
        {
            return $"{seconds / 60:N1}m";
        }
        if (seconds < 86400)
        {
            return $"{seconds / 3600:N1}h";
        }

        return $"{seconds / 86400:N1}d";
    }

    private static List<int> SelectWrinklersToPop(
        WrinklerPopSettings settings,
        double cookieBank,
        double? recommendedPurchaseCost,
        Dictionary<int, double> payoutByWrinkler,
        Dictionary<int, DateTime> attachedAt,
        DateTime now)
    {
        if (settings.Mode == WrinklerPopMode.Never)
        {
            return new List<int>();
        }

        if (settings.Mode == WrinklerPopMode.AfterMinutes)
        {
            TimeSpan ageLimit = TimeSpan.FromMinutes(settings.Minutes);
            return attachedAt
                .Where(entry => now - entry.Value >= ageLimit)
                .Select(entry => entry.Key)
                .ToList();
        }

        if (!recommendedPurchaseCost.HasValue ||
            cookieBank >= recommendedPurchaseCost.Value)
        {
            return new List<int>();
        }

        double cookiesNeeded = recommendedPurchaseCost.Value - cookieBank;
        List<int> selected = new();
        double selectedPayout = 0;
        foreach (KeyValuePair<int, double> entry in payoutByWrinkler.OrderBy(entry => entry.Value))
        {
            selected.Add(entry.Key);
            selectedPayout += entry.Value;
            if (selectedPayout >= cookiesNeeded)
            {
                return selected;
            }
        }

        return new List<int>();
    }

    private static string CreatePopExpression(IReadOnlyCollection<int> wrinklerIds)
    {
        string ids = JsonSerializer.Serialize(wrinklerIds);
        return $$"""
            (() => {
                const ids = {{ids}};
                const poppedBefore = Game.wrinklersPopped;
                const cookiesBefore = Game.cookies;

                for (const id of ids) {
                    const wrinkler = Game.wrinklers.find(
                        candidate => candidate.id === id && candidate.phase === 2
                    );
                    if (wrinkler) {
                        wrinkler.hp = 0;
                    }
                }

                Game.UpdateWrinklers();

                return {
                    count: Game.wrinklersPopped - poppedBefore,
                    payout: Game.cookies - cookiesBefore,
                    ids: ids.filter(id => !Game.wrinklers.some(
                        candidate => candidate.id === id && candidate.phase === 2
                    ))
                };
            })()
            """;
    }

    private static string GetWrinklerCountdown(
        WrinklerPopSettings settings,
        DateTime now,
        double cookieBank,
        double wrinklerPayout,
        double? recommendedPurchaseCost,
        Dictionary<int, double> payoutByWrinkler,
        Dictionary<int, DateTime> attachedAt,
        int wrinklersPopped,
        bool wrinklerSetChanged,
        Queue<(DateTime Timestamp, double Gap)> samples)
    {
        if (settings.Mode == WrinklerPopMode.Never)
        {
            samples.Clear();
            return "Auto-pop disabled.";
        }

        if (wrinklersPopped > 0)
        {
            samples.Clear();
            return "Wrinklers popped; countdown restarted.";
        }

        if (settings.Mode == WrinklerPopMode.AfterMinutes)
        {
            samples.Clear();
            if (attachedAt.Count == 0)
            {
                return "Wrinkler timer: waiting for wrinklers.";
            }

            DateTime nextPop = attachedAt.Values
                .Select(attached => attached.AddMinutes(settings.Minutes))
                .Min();
            return $"Next wrinkler auto-pop in {FormatDuration(Math.Max(0, (nextPop - now).TotalSeconds))}.";
        }

        if (wrinklerSetChanged)
        {
            samples.Clear();
        }

        if (payoutByWrinkler.Count == 0)
        {
            samples.Clear();
            return "Auto-pop ETA: waiting for wrinklers.";
        }

        if (!recommendedPurchaseCost.HasValue)
        {
            samples.Clear();
            return "Auto-pop ETA: waiting for a purchase suggestion.";
        }

        if (cookieBank >= recommendedPurchaseCost.Value)
        {
            samples.Clear();
            return "Suggested purchase is affordable; keeping wrinklers.";
        }

        double gap = recommendedPurchaseCost.Value - cookieBank - wrinklerPayout;
        if (gap <= 0)
        {
            samples.Clear();
            return "Next purchase is funded by wrinklers; popping now.";
        }

        samples.Enqueue((now, gap));
        while (samples.Count > 10 ||
               (samples.Count > 0 && now - samples.Peek().Timestamp > TimeSpan.FromSeconds(12)))
        {
            samples.Dequeue();
        }

        if (samples.Count < 3)
        {
            return "Auto-pop ETA: estimating from recent trend...";
        }

        double? secondsRemaining = EstimateSecondsToThreshold(samples);
        return secondsRemaining.HasValue
            ? $"Estimated auto-pop in {FormatDuration(secondsRemaining.Value)} (recent trend)."
            : "Auto-pop ETA: threshold is not currently getting closer.";
    }

    private static double? EstimateSecondsToThreshold(
        Queue<(DateTime Timestamp, double Gap)> samples)
    {
        (DateTime Timestamp, double Gap)[] points = samples.ToArray();
        DateTime origin = points[0].Timestamp;
        double meanTime = points.Average(point => (point.Timestamp - origin).TotalSeconds);
        double meanGap = points.Average(point => point.Gap);
        double covariance = 0;
        double timeVariance = 0;

        foreach ((DateTime timestamp, double gap) in points)
        {
            double timeOffset = (timestamp - origin).TotalSeconds - meanTime;
            covariance += timeOffset * (gap - meanGap);
            timeVariance += timeOffset * timeOffset;
        }

        if (timeVariance <= 0)
        {
            return null;
        }

        double gapChangePerSecond = covariance / timeVariance;
        if (gapChangePerSecond >= 0)
        {
            return null;
        }

        double secondsRemaining = points[points.Length - 1].Gap / -gapChangePerSecond;
        return double.IsFinite(secondsRemaining) && secondsRemaining >= 0
            ? secondsRemaining
            : null;
    }

    private static JsonElement GetRequiredProperty(
        JsonElement element,
        string propertyName,
        string context)
    {
        if (!element.TryGetProperty(propertyName, out JsonElement value))
        {
            throw new InvalidOperationException(
                $"Opera response is missing '{propertyName}' in {context}."
            );
        }

        return value;
    }

    private static JsonElement GetEvaluationValue(JsonElement responseRoot)
    {
        if (responseRoot.TryGetProperty("error", out JsonElement protocolError))
        {
            string message = protocolError.TryGetProperty("message", out JsonElement errorMessage)
                ? errorMessage.GetString() ?? "Unknown CDP error."
                : "Unknown CDP error.";
            throw new InvalidOperationException($"Opera CDP command failed: {message}");
        }

        JsonElement runtimeResult = GetRequiredProperty(responseRoot, "result", "CDP response");
        if (runtimeResult.TryGetProperty("exceptionDetails", out JsonElement exceptionDetails))
        {
            string message = exceptionDetails.TryGetProperty("exception", out JsonElement exception) &&
                exception.TryGetProperty("description", out JsonElement description)
                    ? description.GetString() ?? "Unknown JavaScript error."
                    : exceptionDetails.TryGetProperty("text", out JsonElement text)
                        ? text.GetString() ?? "Unknown JavaScript error."
                        : "Unknown JavaScript error.";
            throw new InvalidOperationException(
                $"Cookie Clicker JavaScript evaluation failed: {message}"
            );
        }

        JsonElement remoteResult = GetRequiredProperty(
            runtimeResult,
            "result",
            "Runtime.evaluate response"
        );
        return GetRequiredProperty(remoteResult, "value", "Runtime.evaluate result");
    }

    private static async Task<string> EvaluateAsync(
        ClientWebSocket socket,
        int commandId,
        string expression,
        CancellationToken cancellationToken)
    {
        string command = JsonSerializer.Serialize(new
        {
            id = commandId,
            method = "Runtime.evaluate",
            @params = new
            {
                expression,
                returnByValue = true
            }
        });
        byte[] bytes = Encoding.UTF8.GetBytes(command);

        await socket.SendAsync(
            new ArraySegment<byte>(bytes),
            WebSocketMessageType.Text,
            true,
            cancellationToken
        );

        return await ReceiveResponseAsync(socket, commandId, cancellationToken);
    }

    private static async Task<byte[]> CaptureScreenshotAsync(
        ClientWebSocket socket,
        int commandId,
        CancellationToken cancellationToken)
    {
        string command = JsonSerializer.Serialize(new
        {
            id = commandId,
            method = "Page.captureScreenshot",
            @params = new
            {
                format = "png",
                captureBeyondViewport = false
            }
        });
        byte[] bytes = Encoding.UTF8.GetBytes(command);

        await socket.SendAsync(
            new ArraySegment<byte>(bytes),
            WebSocketMessageType.Text,
            true,
            cancellationToken
        );

        string response = await ReceiveResponseAsync(socket, commandId, cancellationToken);
        using JsonDocument document = JsonDocument.Parse(response);
        if (document.RootElement.TryGetProperty("error", out JsonElement protocolError))
        {
            string message = protocolError.TryGetProperty("message", out JsonElement errorMessage)
                ? errorMessage.GetString() ?? "Unknown CDP error."
                : "Unknown CDP error.";
            throw new InvalidOperationException($"Opera screenshot capture failed: {message}");
        }

        JsonElement result = GetRequiredProperty(
            document.RootElement,
            "result",
            "Page.captureScreenshot response"
        );
        string encodedImage = GetRequiredProperty(
            result,
            "data",
            "Page.captureScreenshot result"
        ).GetString() ?? throw new InvalidOperationException(
            "Opera returned an empty screenshot."
        );
        return Convert.FromBase64String(encodedImage);
    }

    private static async Task<string> ReceiveResponseAsync(
        ClientWebSocket socket,
        int expectedId,
        CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[8192];

        while (true)
        {
            using MemoryStream message = new();

            WebSocketReceiveResult result;

            do
            {
                result = await socket.ReceiveAsync(
                    new ArraySegment<byte>(buffer),
                    cancellationToken
                );

                message.Write(buffer, 0, result.Count);

            } while (!result.EndOfMessage);

            string json = Encoding.UTF8.GetString(message.ToArray());

            using JsonDocument document = JsonDocument.Parse(json);

            if (document.RootElement.TryGetProperty("id", out var id) &&
                id.GetInt32() == expectedId)
            {
                return json;
            }
        }
    }
}
