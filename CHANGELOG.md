# Changelog

## [0.22.1-alpha]

### Fixed

- Handled IL2CPP exceptions now keep their managed stack frames when the privacy filter would otherwise remove a recognized Unity method signature. The SDK retains the class and method and omits the namespace and arguments for those frames. If Unity supplies no usable frames, the report still shows the exception type.
