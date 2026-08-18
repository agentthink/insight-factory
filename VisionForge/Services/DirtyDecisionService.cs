namespace VisionForge.Services;

public enum DirtyDecision { Save, Discard, Cancel }

public interface IDirtyDecisionService
{
    Task<DirtyDecision> DecideAsync();
}

/// <summary>把关闭前未保存内容的决策与实际保存动作分离，取消或保存失败都不允许进入清理。</summary>
public static class DirtyDecisionCoordinator
{
    public static async Task<bool> ResolveAsync(bool isDirty, IDirtyDecisionService decision, Func<Task<bool>> save)
    {
        if (!isDirty) return true;
        return await decision.DecideAsync().ConfigureAwait(false) switch
        {
            DirtyDecision.Discard => true,
            DirtyDecision.Save => await save().ConfigureAwait(false),
            _ => false
        };
    }
}
