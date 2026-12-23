# Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
# Licensed under the MIT License.

from myapp_winrt.windows.foundation import Uri

uri = Uri("https://example.com/python")
print(f"Host: {uri.host}")
