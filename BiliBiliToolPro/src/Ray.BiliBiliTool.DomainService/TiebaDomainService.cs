using Microsoft.Extensions.Logging;
using Ray.BiliBiliTool.Agent.Tieba;
using Ray.BiliBiliTool.Agent.Tieba.Dtos;
using Ray.BiliBiliTool.DomainService.Dtos.Tieba;
using Ray.BiliBiliTool.DomainService.Interfaces;

namespace Ray.BiliBiliTool.DomainService;

/// <summary>
/// 贴吧签到编排：校验登录状态 → 拉取关注的贴吧 → 逐个签到。
/// 请求参数与节奏控制对齐上游脚本（Sitoi/dailycheckin）。
/// </summary>
public class TiebaDomainService(ITiebaApi tiebaApi, ILogger<TiebaDomainService> logger)
    : ITiebaDomainService
{
    private const int MaxForumPages = 50;

    public async Task<TiebaAccountProbe> ProbeAsync(
        string cookie,
        CancellationToken cancellationToken
    )
    {
        if (string.IsNullOrWhiteSpace(cookie))
            return new TiebaAccountProbe(false, "Cookie 为空");

        if (string.IsNullOrWhiteSpace(TiebaApi.ReadCookieValue(cookie, "BDUSS")))
            return new TiebaAccountProbe(false, "Cookie 中未找到 BDUSS");

        try
        {
            var tbs = await tiebaApi.GetTbsAsync(cookie, cancellationToken);
            return new TiebaAccountProbe(tbs.IsLoggedIn, tbs.Message);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "贴吧账号检测失败");
            return new TiebaAccountProbe(false, $"检测异常：{e.Message}");
        }
    }

    public async Task<TiebaAccountCheckInResult> CheckInAsync(
        int accountIndex,
        string accountName,
        string cookie,
        TiebaCheckInOptions options,
        CancellationToken cancellationToken
    )
    {
        var outcomes = new List<TiebaForumOutcome>();

        if (string.IsNullOrWhiteSpace(TiebaApi.ReadCookieValue(cookie, "BDUSS")))
        {
            return new TiebaAccountCheckInResult(
                accountIndex,
                accountName,
                false,
                "Cookie 中未找到 BDUSS",
                0,
                0,
                0,
                0,
                0,
                outcomes
            );
        }

        var tbs = await tiebaApi.GetTbsAsync(cookie, cancellationToken);
        if (!tbs.IsLoggedIn)
        {
            return new TiebaAccountCheckInResult(
                accountIndex,
                accountName,
                false,
                tbs.Message,
                0,
                0,
                0,
                0,
                0,
                outcomes
            );
        }

        var userName = await tiebaApi.GetLoginUserNameAsync(cookie, cancellationToken);
        if (!string.IsNullOrWhiteSpace(userName))
            logger.LogInformation("账号 {index} 昵称：{userName}", accountIndex + 1, userName);

        var forums = await GetFavoriteForumsAsync(cookie, cancellationToken);
        if (forums.Count == 0)
        {
            return new TiebaAccountCheckInResult(
                accountIndex,
                accountName,
                true,
                "获取贴吧列表失败，无法完成签到",
                0,
                0,
                0,
                0,
                0,
                outcomes
            );
        }

        logger.LogInformation(
            "账号 {index} 共获取到 {count} 个关注的贴吧，开始签到",
            accountIndex + 1,
            forums.Count
        );

        var success = 0;
        var alreadySigned = 0;
        var blocked = 0;
        var failed = 0;

        // 吧名失效自愈用的 fid → 当前吧名 映射，首次遇到 340006 时才拉取
        Dictionary<string, string>? refreshedNames = null;

        for (var index = 0; index < forums.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var forum = forums[index];

            if (index > 0)
                await Task.Delay(
                    RandomDelay(options.SignIntervalMinMs, options.SignIntervalMaxMs),
                    cancellationToken
                );

            if (options.RestEveryCount > 0 && (index + 1) % options.RestEveryCount == 0)
            {
                logger.LogInformation("签到进度 {done}/{total}，休息一下", index + 1, forums.Count);
                await Task.Delay(
                    RandomDelay(options.RestMinMs, options.RestMaxMs),
                    cancellationToken
                );
            }

            try
            {
                var result = await tiebaApi.SignForumAsync(
                    cookie,
                    forum.Id,
                    forum.Name,
                    tbs.Tbs,
                    cancellationToken
                );

                if (result.IsSuccess)
                {
                    success++;
                    var rank = result.SignRank.HasValue
                        ? $"，第 {result.SignRank.Value} 个签到"
                        : "";
                    outcomes.Add(new TiebaForumOutcome(forum.Name, "success", $"签到成功{rank}"));
                    logger.LogInformation("【{forum}】签到成功{rank}", forum.Name, rank);
                }
                else if (result.IsAlreadySigned)
                {
                    alreadySigned++;
                    outcomes.Add(
                        new TiebaForumOutcome(
                            forum.Name,
                            "already",
                            string.IsNullOrWhiteSpace(result.ErrorMessage)
                                ? "今日已签到"
                                : result.ErrorMessage
                        )
                    );
                    logger.LogInformation("【{forum}】今日已签到", forum.Name);
                }
                else if (result.IsBlocked)
                {
                    // 340006 常见于吧改名后旧名失效：刷新一次关注列表，按 fid 找当前名重试
                    refreshedNames ??= await GetForumNameMapAsync(cookie, cancellationToken);
                    if (
                        refreshedNames.TryGetValue(forum.Id, out var freshName)
                        && freshName != forum.Name
                    )
                    {
                        logger.LogInformation(
                            "【{oldName}】吧名已变更为【{freshName}】，用新名重试签到",
                            forum.Name,
                            freshName
                        );
                        var retry = await tiebaApi.SignForumAsync(
                            cookie,
                            forum.Id,
                            freshName,
                            tbs.Tbs,
                            cancellationToken
                        );
                        if (retry.IsSuccess)
                        {
                            success++;
                            var retryRank = retry.SignRank.HasValue
                                ? $"，第 {retry.SignRank.Value} 个签到"
                                : "";
                            outcomes.Add(
                                new TiebaForumOutcome(
                                    freshName,
                                    "success",
                                    $"签到成功{retryRank}（原名 {forum.Name} 已变更）"
                                )
                            );
                            logger.LogInformation(
                                "【{freshName}】签到成功{rank}",
                                freshName,
                                retryRank
                            );
                        }
                        else if (retry.IsAlreadySigned)
                        {
                            alreadySigned++;
                            outcomes.Add(
                                new TiebaForumOutcome(
                                    freshName,
                                    "already",
                                    $"今日已签到（原名 {forum.Name} 已变更）"
                                )
                            );
                            logger.LogInformation("【{freshName}】今日已签到", freshName);
                        }
                        else
                        {
                            blocked++;
                            outcomes.Add(
                                new TiebaForumOutcome(
                                    forum.Name,
                                    "blocked",
                                    $"吧名已变更为 {freshName}，重试仍失败：{retry.ErrorMessage ?? retry.ErrorCode}"
                                )
                            );
                            logger.LogInformation(
                                "【{forum}】重试新名 {freshName} 仍失败：{msg}",
                                forum.Name,
                                freshName,
                                retry.ErrorMessage ?? retry.ErrorCode
                            );
                        }
                    }
                    else
                    {
                        blocked++;
                        outcomes.Add(
                            new TiebaForumOutcome(
                                forum.Name,
                                "blocked",
                                "吧名失效或已被屏蔽（关注列表中已无同名贴吧）"
                            )
                        );
                        logger.LogInformation(
                            "【{forum}】吧名失效或已被屏蔽（关注列表中已无同名贴吧）",
                            forum.Name
                        );
                    }
                }
                else
                {
                    failed++;
                    outcomes.Add(
                        new TiebaForumOutcome(
                            forum.Name,
                            "failed",
                            string.IsNullOrWhiteSpace(result.ErrorMessage)
                                ? $"签到失败（错误码 {result.ErrorCode}）"
                                : result.ErrorMessage
                        )
                    );
                    logger.LogWarning(
                        "【{forum}】签到失败：{msg}",
                        forum.Name,
                        result.ErrorMessage
                    );
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                failed++;
                outcomes.Add(new TiebaForumOutcome(forum.Name, "failed", $"签到异常：{e.Message}"));
                logger.LogWarning(e, "【{forum}】签到异常", forum.Name);
            }
        }

        var message =
            $"贴吧总数 {forums.Count}，签到成功 {success}，已经签到 {alreadySigned}，"
            + $"被屏蔽 {blocked}，签到失败 {failed}";

        return new TiebaAccountCheckInResult(
            accountIndex,
            accountName,
            true,
            message,
            forums.Count,
            success,
            alreadySigned,
            blocked,
            failed,
            outcomes
        );
    }

    private async Task<List<TiebaForum>> GetFavoriteForumsAsync(
        string cookie,
        CancellationToken cancellationToken
    )
    {
        var forums = new List<TiebaForum>();
        for (var page = 1; page <= MaxForumPages; page++)
        {
            var pageResult = await tiebaApi.GetFavoriteForumsAsync(cookie, page, cancellationToken);
            if (!pageResult.IsSuccess)
                throw new InvalidOperationException($"获取关注贴吧第 {page} 页失败：{pageResult.ErrorMessage}");
            forums.AddRange(pageResult.Forums);

            if (!pageResult.HasMore)
                break;
            if (page == MaxForumPages)
                throw new InvalidOperationException("关注贴吧列表超过分页上限，无法确认已获取全部贴吧");

            if (page < MaxForumPages)
                await Task.Delay(RandomDelay(1000, 2000), cancellationToken);
        }

        return forums;
    }

    /// <summary>重新拉取关注列表并构建 fid → 当前吧名 的映射（用于吧改名后的自愈重试）。</summary>
    private async Task<Dictionary<string, string>> GetForumNameMapAsync(
        string cookie,
        CancellationToken cancellationToken
    )
    {
        var fresh = await GetFavoriteForumsAsync(cookie, cancellationToken);
        return fresh.GroupBy(f => f.Id).ToDictionary(g => g.Key, g => g.First().Name);
    }

    private static TimeSpan RandomDelay(int minMs, int maxMs)
    {
        var min = Math.Max(0, minMs);
        var max = Math.Max(min, maxMs);
        return TimeSpan.FromMilliseconds(Random.Shared.Next(min, max + 1));
    }
}
