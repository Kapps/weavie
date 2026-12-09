#include <sys/param.h>
#include <sys/stat.h>
#include <errno.h>
#include <fcntl.h>

// F_GETPATH is variadic, so Darwin's arm64 ABI requires a native caller.
int weavie_file_path(int fd, char *path, int size, int directory) {
	struct stat status;
	if (fstat(fd, &status) < 0) return -1;
	if (directory ? !S_ISDIR(status.st_mode) : !S_ISREG(status.st_mode)) return 1;
	if (size < MAXPATHLEN) {
		errno = EINVAL;
		return -1;
	}
	return fcntl(fd, F_GETPATH, path);
}
