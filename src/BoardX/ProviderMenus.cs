using System;
using System.Collections.Generic;
using System.Reflection;
using BoardX.Core;
using IPA.Loader;
using HMUI;
using Zenject;

namespace BoardX;

internal sealed class ProviderMenus(DiContainer menu, SoloFreePlayFlowCoordinator? solo, DiagnosticJournal journal, IPA.Logging.Logger logger)
{
    private readonly Dictionary<RatingProvider, Action?> _actions = new();
    private MainFlowCoordinator? _main;

    internal bool Available(RatingProvider provider)
    {
        if (_actions.TryGetValue(provider, out var cached)) return cached != null;
        Action? action = null;
        string reason = "available";
        try
        {
            var bl = provider == RatingProvider.BeatLeader;
            var assembly = PluginManager.GetPluginFromId(bl ? "BeatLeader" : "ScoreSaber")?.Assembly;
            if (assembly == null) reason = "modAbsent";
            else
            {
                var (type, method) = ProviderMenuContract.Resolve(provider, assembly.GetType);
                if (solo == null || (_main ??= menu.TryResolve(typeof(MainFlowCoordinator)) as MainFlowCoordinator) == null)
                    reason = "flowUnavailable";
                else if (!menu.HasBinding(type)) reason = "bindingMissing";
                else if (menu.TryResolve(type) is not { } target) reason = "bindingUnavailable";
                else action = () => ProviderMenuContract.Open(provider, method, target);
            }
        }
        catch (Exception error)
        {
            reason = error is MissingMemberException or TypeLoadException or AmbiguousMatchException ? "incompatibleApi" : "resolutionFailed";
            logger.Warn("BoardX provider menu " + provider + ": " + error.GetType().Name);
        }
        _actions[provider] = action;
        journal.Record(BoardRunMode.Normal, "providerMenu", "availability", provider,
            data: new { available = action != null, reason });
        return action != null;
    }

    internal bool Open(RatingProvider provider, Action beforePresent)
    {
        journal.Record(BoardRunMode.Normal, "providerMenu", "openAttempt", provider);
        try
        {
            if (!Available(provider)) return Result("unavailable");
            // Both native actions present a child of the solo flow. HMUI sets the
            // child/transition state synchronously, including during dismissal.
            if (solo == null || _main == null || _main.isInTransition || solo.isInTransition
                || solo.childFlowCoordinator != null || _main.YoungestChildFlowCoordinatorOrSelf() != solo)
                return Result("contextBusy");

            beforePresent();
            _actions[provider]!();
            return Result(solo.childFlowCoordinator != null ? "presented" : "presentationRejected");
        }
        catch (Exception error)
        {
            var cause = error is TargetInvocationException { InnerException: { } inner } ? inner : error;
            _actions[provider] = null;
            journal.Record(BoardRunMode.Normal, "providerMenu", "availability", provider,
                data: new { available = false, reason = "invocationFailed" });
            logger.Warn("BoardX provider menu " + provider + ": " + cause.GetType().Name);
            return Result("invocationFailed", cause.GetType().Name);
        }

        bool Result(string reason, string? error = null)
        {
            var opened = reason == "presented";
            journal.Record(BoardRunMode.Normal, "providerMenu", "openResult", provider,
                data: new { reason, error }, outcome: opened ? "success" : "failure");
            return opened;
        }
    }
}
