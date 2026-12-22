using gAPI.Core.Attributes;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace gAPI.Core.Server.Entities;

[IsHidden]
public class UserIpSessionTokenRouteRequest
{
    public UserIpSessionTokenRouteRequest() { }
    public UserIpSessionTokenRouteRequest(
        UserIpSessionTokenRoute userIpSessionCompanyTokenRoute,
        DateTimeOffset date)
        : this(userIpSessionCompanyTokenRoute.Id, date)
    {
    }

    public UserIpSessionTokenRouteRequest(long routeId, DateTimeOffset date)
    {
        UserIpSessionTokenRouteId = routeId;
        Year = Convert.ToInt16(date.Year);
        Month = Convert.ToByte(date.Month);
        Day = Convert.ToByte(date.Day);
        Hour = Convert.ToByte(date.Hour);
        Count = 1;
    }

    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public long Id { get; set; }

    public long UserIpSessionTokenRouteId { get; set; }
    public virtual UserIpSessionTokenRoute? UserIpSessionTokenRoute { get; set; }

    public short Year { get; set; }
    public byte Month { get; set; }
    public byte Day { get; set; }
    public byte Hour { get; set; }

    [MaxLength(1024)]
    public string Method { get; set; } = string.Empty;

    public int Count { get; set; }
}