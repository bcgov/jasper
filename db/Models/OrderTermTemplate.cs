using System;
using MongoDB.EntityFrameworkCore;
using Scv.Db.Contants;

namespace Scv.Db.Models;

[Collection(CollectionNameConstants.ORDER_TERM_TEMPLATES)]
public class OrderTermTemplate : EntityBase
{
    public required string TermCode { get; set; }
    public required string TermPart { get; set; }
    public required string TermTopic { get; set; }
    public required string TermTitle { get; set; }
    public required string TermText { get; set; }
    public required DateOnly EffectiveDate { get; set; }
    public DateOnly? ExpiryDate { get; set; }
}
