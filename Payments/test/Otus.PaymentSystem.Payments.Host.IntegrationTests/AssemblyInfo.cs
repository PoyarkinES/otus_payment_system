using Xunit;

// Каждый тест поднимает собственный WebApplicationFactory и применяет миграции
// к одной и той же тестовой базе, поэтому классы выполняются последовательно.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
