using ActsValidator.Domain.Shared;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ActsValidator.Presentation.Extensions;

public static class ApiExtensions
{
    public static ActionResult ToResponse(this Error error)
    {
        var envelope = Envelope.Error(error);
        
        return new ObjectResult(envelope) { StatusCode = GetStatusCode(error) };
    }

    public static ActionResult ToResponse(this ErrorList errors)
    {
        if (errors.Any() == false)
            return new ObjectResult(null) { StatusCode = StatusCodes.Status500InternalServerError };
        
        Envelope envelope = Envelope.Error(errors);
        
        return new ObjectResult(envelope) { StatusCode = GetStatusCode(errors) };
    }

    private static int GetStatusCode(ErrorList errors)
    {
        if (errors.All(error => error.ErrorType is ErrorType.Validation or ErrorType.Required))
            return StatusCodes.Status400BadRequest;

        if (errors.Count() > 1)
            return StatusCodes.Status500InternalServerError;

        return errors.First().ErrorType switch
        {
            ErrorType.NotFound => StatusCodes.Status404NotFound,
            ErrorType.Conflict => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status500InternalServerError
        };
    }
}
