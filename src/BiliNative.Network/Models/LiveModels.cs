namespace BiliNative.Network.Models;

/// <summary>A live sub-area (二级分区).</summary>
/// <param name="Id">Area id; 0 for the 全部 entry of a parent area.</param>
/// <param name="ParentId">Parent area the rooms are listed under; for the hot areas of 推荐 this is their own parent.</param>
public sealed record LiveArea(int Id, int ParentId, string Name);

/// <summary>A parent live area (一级分区) with its sub-areas; id 0 is 推荐.</summary>
public sealed record LiveAreaGroup(int Id, string Name, IReadOnlyList<LiveArea> Areas);

/// <summary>A live room card.</summary>
/// <param name="CoverUrl">Room cover (https); the key frame when the room has no cover.</param>
/// <param name="Online">Popularity count shown on the cover.</param>
public sealed record LiveRoom(long RoomId, string Title, string CoverUrl, string AnchorName, string FaceUrl, long Online, string AreaName)
{
    public string Url => $"https://live.bilibili.com/{RoomId}";
}

/// <summary>One page of live rooms.</summary>
public sealed record LiveRoomPage(IReadOnlyList<LiveRoom> Rooms, bool HasMore);
