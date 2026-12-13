# Changelog

## [0.20.1-alpha]

### Fixed

- With persistent storage, the SDK now retries the original anonymous consent grant on a later start if the server temporarily requires verified credentials. Retries respect backoff and yield to a newer denial.
