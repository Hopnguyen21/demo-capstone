namespace SmartFarm.Domain.Enums;

/// <summary>Thay đổi của một lịch điều khiển sau khi tạo (lúc tạo đã có CreatedAtUtc của lịch).</summary>
public enum ControlScheduleEventType { ScheduleUpdated, SchedulePaused, ScheduleResumed, ScheduleArchived }
