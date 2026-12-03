extern alias ReferencedDapper;

using System;
using System.Collections.Generic;
using System.Data;
using Hangfire.Logging;
using Moq;
using Xunit;
using ReferencedDapper::Dapper;

// ReSharper disable AssignNullToNotNullAttribute

namespace Hangfire.SqlServer.Tests
{
    public class SqlServerTransactionJobFacts
    {
        private const string JobId = "id";
        private const string Queue = "queue";

        private readonly Mock<IDbConnection> _connection;
        private readonly Mock<IDbTransaction> _transaction;
        private readonly Mock<SqlServerStorage> _storage;

        public SqlServerTransactionJobFacts()
        {
            _connection = new Mock<IDbConnection>();
            _transaction = new Mock<IDbTransaction>();
            _storage = new Mock<SqlServerStorage>(ConnectionUtils.GetConnectionString());
        }

        [Fact]
        public void Ctor_ThrowsAnException_WhenStorageIsNull()
        {
            var exception = Assert.Throws<ArgumentNullException>(
                () => new SqlServerTransactionJob(null, _connection.Object, _transaction.Object, JobId, Queue));

            Assert.Equal("storage", exception.ParamName);
        }

        [Fact]
        public void Ctor_ThrowsAnException_WhenConnectionIsNull()
        {
            var exception = Assert.Throws<ArgumentNullException>(
                () => new SqlServerTransactionJob(_storage.Object, null, _transaction.Object, JobId, Queue));

            Assert.Equal("connection", exception.ParamName);
        }

        [Fact]
        public void Ctor_ThrowsAnException_WhenTransactionIsNull()
        {
            var exception = Assert.Throws<ArgumentNullException>(
                () => new SqlServerTransactionJob(_storage.Object, _connection.Object, null, JobId, Queue));

            Assert.Equal("transaction", exception.ParamName);
        }

        [Fact]
        public void Ctor_ThrowsAnException_WhenJobIdIsNull()
        {
            var exception = Assert.Throws<ArgumentNullException>(
                () => new SqlServerTransactionJob(_storage.Object, _connection.Object, _transaction.Object, null, Queue));

            Assert.Equal("jobId", exception.ParamName);
        }

        [Fact]
        public void Ctor_ThrowsAnException_WhenQueueIsNull()
        {
            var exception = Assert.Throws<ArgumentNullException>(
                () => new SqlServerTransactionJob(_storage.Object, _connection.Object, _transaction.Object, JobId, null));

            Assert.Equal("queue", exception.ParamName);
        }

        [Fact]
        public void Ctor_CorrectlySets_AllInstanceProperties()
        {
            var fetchedJob = new SqlServerTransactionJob(_storage.Object, _connection.Object, _transaction.Object, JobId, Queue);

            Assert.Equal(JobId, fetchedJob.JobId);
            Assert.Equal(Queue, fetchedJob.Queue);
        }

        [Fact, CleanDatabase]
        public void RemoveFromQueue_CommitsTheTransaction()
        {
            // Arrange
            var processingJob = CreateFetchedJob("1", "default");

            // Act
            processingJob.RemoveFromQueue();

            // Assert
            _transaction.Verify(x => x.Commit());
        }

        [Fact, CleanDatabase]
        public void Requeue_RollsbackTheTransaction()
        {
            // Arrange
            var processingJob = CreateFetchedJob("1", "default");

            // Act
            processingJob.Requeue();

            // Assert
            _transaction.Verify(x => x.Rollback());
        }

        [Fact, CleanDatabase]
        public void Dispose_DisposesTheTransactionAndConnection()
        {
            var processingJob = CreateFetchedJob("1", "queue");

            // Act
            processingJob.Dispose();

            // Assert
            _transaction.Verify(x => x.Dispose());
            _connection.Verify(x => x.Dispose());
        }

        [Theory, CleanDatabase]
        [InlineData(false), InlineData(true)]
        public void RemoveFromQueue_WithExpectedState_CommitsTransaction_WhenStatesMatch(bool useMicrosoftDataSqlClient)
        {
            UseConnection((connection, storage) =>
            {
                var jobId = CreateJobRecord(connection, "Enqueued");
                CreateSimpleJobQueueRecord(connection);

                RemoveFromQueue(storage, connection, jobId.ToString(), expectedState: "Enqueued");
            }, useMicrosoftDataSqlClient);
            
            UseConnection((connection, _) =>
            {
                Assert.Null(connection.QuerySingleOrDefault($"select * from {Constants.DefaultSchema}.JobQueue"));
            }, useMicrosoftDataSqlClient);
        }
        
        [Theory, CleanDatabase]
        [InlineData(false), InlineData(true)]
        public void RemoveFromQueue_WithExpectedState_RollbacksTransaction_WhenStatesDoNotMatch(bool useMicrosoftDataSqlClient)
        {
            UseConnection((connection, storage) =>
            {
                var jobId = CreateJobRecord(connection, "Succeeded");
                CreateSimpleJobQueueRecord(connection);

                RemoveFromQueue(storage, connection, jobId.ToString(), expectedState: "Enqueued");
            }, useMicrosoftDataSqlClient);
            
            UseConnection((connection, _) =>
            {
                Assert.NotNull(connection.QuerySingleOrDefault($"select * from {Constants.DefaultSchema}.JobQueue"));
            }, useMicrosoftDataSqlClient);
        }

        [Theory, CleanDatabase]
        [InlineData(false), InlineData(true)]
        public void RemoveFromQueue_WithExpectedState_CommitsTransaction_WhenJobDoesNotExist_RergardlessOfExpectedState(bool useMicrosoftDataSqlClient)
        {
            UseConnection((connection, storage) =>
            {
                RemoveFromQueue(storage, connection, "12345", expectedState: "Enqueued");
            }, useMicrosoftDataSqlClient);
            
            UseConnection((connection, _) =>
            {
                Assert.Null(connection.QuerySingleOrDefault($"select * from {Constants.DefaultSchema}.JobQueue"));
            }, useMicrosoftDataSqlClient);
        }
        
        [Theory, CleanDatabase]
        [InlineData(false), InlineData(true)]
        public void RemoveFromQueue_WithNullExpectedState_CommitsTransaction_RegardlessOfJobState(bool useMicrosoftDataSqlClient)
        {
            UseConnection((connection, storage) =>
            {
                var jobId = CreateJobRecord(connection, "Succeeded");
                CreateSimpleJobQueueRecord(connection);

                RemoveFromQueue(storage, connection, jobId.ToString(), expectedState: null);
            }, useMicrosoftDataSqlClient);
            
            UseConnection((connection, _) =>
            {
                Assert.Null(connection.QuerySingleOrDefault($"select * from {Constants.DefaultSchema}.JobQueue"));
            }, useMicrosoftDataSqlClient);
        }

        private SqlServerTransactionJob CreateFetchedJob(string jobId, string queue)
        {
            return new SqlServerTransactionJob(_storage.Object, _connection.Object, _transaction.Object, jobId, queue);
        }
        
        private static int CreateJobRecord(IDbConnection connection, string stateName)
        {
            var arrangeSql = $@"
insert into [{Constants.DefaultSchema}].Job (StateName, InvocationData, Arguments, CreatedAt)
values (@stateName, N'', N'', getutcdate());
select scope_identity() as Id";

            return connection.QuerySingle<int>(arrangeSql, new { stateName });
        }

        private static void CreateSimpleJobQueueRecord(IDbConnection connection)
        {
            var arrangeSql = $@"
insert into [{Constants.DefaultSchema}].JobQueue (JobId, Queue)
values (12345, N'default');";

            connection.Execute(arrangeSql);
        }

        private static void RemoveFromQueue(SqlServerStorage storage, IDbConnection connection, string jobId, string expectedState)
        {
            using (var transaction = connection.BeginTransaction())
            {
                connection.Execute($@"delete top(1) from [{Constants.DefaultSchema}].JobQueue", transaction: transaction);
                
                using (var fetched = new SqlServerTransactionJob(storage, connection, transaction, jobId, "default"))
                {
                    fetched.RemoveFromQueue(expectedState);
                }
            }
        }
        
        private static void UseConnection(Action<IDbConnection, SqlServerStorage> action, bool useMicrosoftDataSqlClient)
        {
            var storage = new SqlServerStorage(
                () => ConnectionUtils.CreateConnection(useMicrosoftDataSqlClient),
                new SqlServerStorageOptions { SlidingInvisibilityTimeout = TimeSpan.FromSeconds(10) });

            using (var connection = ConnectionUtils.CreateConnection(useMicrosoftDataSqlClient))
            {
                action(connection, storage);
            }
        }
    }
}
