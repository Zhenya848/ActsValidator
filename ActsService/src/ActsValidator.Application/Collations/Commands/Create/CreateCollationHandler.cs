using ActsValidator.Application.Abstractions;
using ActsValidator.Application.Providers;
using ActsValidator.Application.Repositories;
using ActsValidator.Domain;
using ActsValidator.Domain.Collations;
using ActsValidator.Domain.Shared;
using ActsValidator.Domain.Shared.ValueObjects.Dtos;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;

namespace ActsValidator.Application.Collations.Commands.Create;

public class CreateCollationHandler : ICommandHandler<CreateCollationCommand, Result<CollationDto, ErrorList>>
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAppRepository _appRepository;
    private readonly IFileProvider _fileProvider;
    private readonly ILogger<CreateCollationHandler> _logger;
    private readonly IGreeterService _greeterService;

    public CreateCollationHandler(
        IUnitOfWork unitOfWork, 
        IAppRepository appRepository,
        IFileProvider fileProvider,
        ILogger<CreateCollationHandler> logger,
        IGreeterService greeterService)
    {
        _unitOfWork = unitOfWork;
        _appRepository = appRepository;
        _fileProvider = fileProvider;
        _logger = logger;
        _greeterService = greeterService;
    }

    public async Task<Result<CollationDto, ErrorList>> Handle(
        CreateCollationCommand command,
        CancellationToken cancellationToken = default)
    {
        var file1Cells = _fileProvider.GetCollationRows(command.Stream1);
        var file2Cells = _fileProvider.GetCollationRows(command.Stream2, true);

        if (file1Cells.IsFailure || file2Cells.IsFailure)
        {
            var errors = new List<Error>();
            
            if (file1Cells.IsFailure)
                errors.AddRange(FileErrors(1, file1Cells.Error));
            
            if (file2Cells.IsFailure)
                errors.AddRange(FileErrors(2, file2Cells.Error));
            
            return (ErrorList)errors;
        }
        
        var collationResult = Collation
            .Create(command.UserId, command.Act1Name, command.Act2Name, file1Cells.Value.ToList(), file2Cells.Value.ToList());
        
        if (collationResult.IsFailure)
            return collationResult.Error;

        using var transaction = await _unitOfWork.BeginTransaction(cancellationToken);
        try
        {
            _appRepository.AddCollation(collationResult.Value);
            
            await _unitOfWork.SaveChanges(cancellationToken);

            var makeActionResult = await _greeterService.MakeAction(command.UserId, cancellationToken);

            if (makeActionResult.IsFailure)
            {
                transaction.Rollback();
                return makeActionResult.Error;
            }
            
            transaction.Commit();
            _logger.LogInformation("Successfully created new collation with id: {id}", collationResult.Value.Id);

            return GetResult(collationResult.Value);
        }
        catch (Exception ex)
        {
            _logger.LogError("Unable to create collation. {error}", ex.Message);
            transaction.Rollback();

            return (ErrorList)Error.Failure(
                "collation.create.failure", 
                $"Unable to create collation: {ex.Message}");
        }
    }

    private static IEnumerable<Error> FileErrors(int number, ErrorList errors) =>
        errors.Select(error => error.ErrorType == ErrorType.Validation
            ? Error.Validation(error.Code, $"Акт {number} · {error.Message}", error.InvalidField)
            : error);

    private CollationDto GetResult(Collation collation)
    {
        var discrepancies = collation.CollationErrors
            .Select(x => new DiscrepancyDto(
                x.Row1, x.Row2, x.Field.ToString(), x.Difference, x.Severity))
            .ToArray();
        
        return new CollationDto(
            collation.UserId, 
            collation.Id, 
            collation.Act1Name, 
            collation.Act2Name, 
            collation.CoincidencesCount, 
            collation.RowsProcessed, 
            discrepancies, 
            collation.Status.ToString(),
            collation.CreatedAt);
    }
}
